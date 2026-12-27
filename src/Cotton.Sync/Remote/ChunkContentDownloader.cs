// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Cotton.Sdk;
using Cotton.Sdk.Files;

namespace Cotton.Sync.Remote
{
    internal class ChunkContentDownloader(ICottonFileClient _files, SdkRemoteFileSynchronizerOptions _options)
    {
        private const int CopyBufferSize = 1024 * 128;

        public async Task DownloadAsync(
            RemoteFileDownloadIdentity file,
            Stream destination,
            IProgress<long>? progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentException.ThrowIfNullOrWhiteSpace(file.ETag);
            cancellationToken.ThrowIfCancellationRequested();
            if (file.SizeBytes is < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(file));
            }

            if (file.SizeBytes == 0)
            {
                return;
            }

            await using DownloadChunkCache cache = await DownloadChunkCache
                .AcquireAsync(_options.DownloadCacheDirectory, file.NodeFileId, file.ETag, cancellationToken)
                .ConfigureAwait(false);

            long transferred = 0;
            object progressGate = new();
            DownloadChunkProgress CreateChunkProgress()
            {
                return new DownloadChunkProgress(delta =>
                {
                    lock (progressGate)
                    {
                        transferred += delta;
                        progress?.Report(transferred);
                    }
                });
            }

            for (int validationAttempt = 0; ; validationAttempt++)
            {
                bool refreshAllChunks = validationAttempt > 0;
                try
                {
                    int chunkCount = 0;
                    DownloadChunkProgress firstProgress = CreateChunkProgress();
                    string firstPath = await GetChunkWithRetryAsync(
                        cache,
                        0,
                        async (stream, token) =>
                        {
                            CottonContentChunkDownloadResult result = await _files.DownloadContentChunkAsync(
                                file.NodeFileId, 0, stream, file.ETag, firstProgress, token).ConfigureAwait(false);
                            chunkCount = result.ChunkCount;
                        },
                        refresh: true,
                        cancellationToken).ConfigureAwait(false);
                    if (chunkCount <= 0 || (file.SizeBytes.HasValue && chunkCount > file.SizeBytes.Value))
                    {
                        throw new InvalidDataException("Server returned an invalid content chunk count.");
                    }

                    string[] paths = new string[chunkCount];
                    paths[0] = firstPath;
                    long completed = new FileInfo(firstPath).Length;
                    firstProgress.Report(completed);
                    await Parallel.ForEachAsync(
                        Enumerable.Range(1, chunkCount - 1),
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = _options.MaxConcurrentChunkDownloads,
                            CancellationToken = cancellationToken,
                        },
                        async (chunkNumber, token) =>
                        {
                            DownloadChunkProgress chunkProgress = CreateChunkProgress();
                            string path = await GetChunkWithRetryAsync(
                                cache,
                                chunkNumber,
                                async (stream, downloadToken) =>
                                {
                                    CottonContentChunkDownloadResult result = await _files.DownloadContentChunkAsync(
                                        file.NodeFileId,
                                        chunkNumber,
                                        stream,
                                        file.ETag,
                                        chunkProgress,
                                        cancellationToken: downloadToken).ConfigureAwait(false);
                                    if (result.ChunkCount != chunkCount)
                                    {
                                        throw new InvalidDataException("Content chunk count changed during download.");
                                    }
                                },
                                refresh: refreshAllChunks,
                                token).ConfigureAwait(false);
                            paths[chunkNumber] = path;
                            long length = new FileInfo(path).Length;
                            Interlocked.Add(ref completed, length);
                            chunkProgress.Report(length);
                        }).ConfigureAwait(false);

                    if (file.SizeBytes.HasValue && completed != file.SizeBytes.Value)
                    {
                        throw new InvalidDataException(
                            $"Downloaded content chunks total {completed} bytes; expected {file.SizeBytes.Value} bytes.");
                    }

                    await VerifyCachedContentAsync(paths, file.ETag, file.SizeBytes, cancellationToken)
                        .ConfigureAwait(false);

                    foreach (string path in paths)
                    {
                        await using FileStream source = new(
                            path, FileMode.Open, FileAccess.Read, FileShare.Read,
                            CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        await source.CopyToAsync(destination, CopyBufferSize, cancellationToken).ConfigureAwait(false);
                    }

                    cache.Complete();
                    return;
                }
                catch (InvalidDataException exception) when (validationAttempt == 0)
                {
                    Trace.TraceWarning(
                        "Cached content validation failed; refreshing all chunks before retrying: {0}",
                        exception.Message);
                    lock (progressGate)
                    {
                        transferred = 0;
                    }
                    cache.Complete();
                }
                catch (InvalidDataException)
                {
                    cache.Complete();
                    throw;
                }
            }
        }

        private static async Task VerifyCachedContentAsync(
            IReadOnlyList<string> paths,
            string expectedETag,
            long? expectedSizeBytes,
            CancellationToken cancellationToken)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[CopyBufferSize];
            long totalBytes = 0;
            foreach (string path in paths)
            {
                await using FileStream source = new(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    totalBytes += read;
                }
            }

            if (expectedSizeBytes.HasValue && totalBytes != expectedSizeBytes.Value)
            {
                throw new InvalidDataException(
                    $"Downloaded content chunks total {totalBytes} bytes; expected {expectedSizeBytes.Value} bytes.");
            }

            string expectedHash = expectedETag[7..];
            string actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Downloaded content chunks do not match the remote content ETag.");
            }
        }

        private async Task<string> GetChunkWithRetryAsync(
            DownloadChunkCache cache,
            int chunkNumber,
            Func<Stream, CancellationToken, Task> download,
            bool refresh,
            CancellationToken cancellationToken)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await cache.GetChunkAsync(
                        chunkNumber, download, refresh, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    !cancellationToken.IsCancellationRequested
                    && attempt < _options.MaxDownloadChunkAttempts
                    && IsRetryable(exception))
                {
                    Trace.TraceWarning(
                        "Content chunk {0} failed; retrying attempt {1}: {2}",
                        chunkNumber, attempt + 1, exception.Message);
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private static bool IsRetryable(Exception exception)
        {
            return exception switch
            {
                EndOfStreamException => true,
                HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded } => true,
                IOException { InnerException: SocketException } => true,
                CottonApiException apiException => apiException.StatusCode is HttpStatusCode.OK
                    or HttpStatusCode.RequestTimeout
                    or HttpStatusCode.TooManyRequests
                    or HttpStatusCode.InternalServerError
                    or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout,
                HttpRequestException requestException => requestException.StatusCode is null
                    or HttpStatusCode.RequestTimeout
                    or HttpStatusCode.TooManyRequests
                    or HttpStatusCode.InternalServerError
                    or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout,
                TimeoutException => true,
                TaskCanceledException => true,
                _ => false,
            };
        }
    }
}
