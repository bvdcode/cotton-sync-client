// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Security.Cryptography;
using Cotton.Sync;
using Cotton.Sync.App.Runners;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesHydrationCoordinator : IWindowsCloudFilesCallbackHandler
    {
        private const int TransferBufferSize = 1024 * 1024;

        private readonly IWindowsCloudFilesRemoteContentProvider _contentProvider;
        private readonly IWindowsCloudFilesNativeApi _nativeApi;
        private readonly IWindowsCloudFilesDiagnostics _diagnostics;
        private readonly WindowsCloudFilesNativeOperationExecutor _operationExecutor;
        private readonly Func<Guid, IProgress<SyncTransferProgress>?> _transferProgressFactory;
        private readonly string _tempDirectory;
        private readonly SyncPairRunnerRetryOptions _downloadRetryOptions;

        public WindowsCloudFilesHydrationCoordinator(
            IWindowsCloudFilesRemoteContentProvider contentProvider,
            IWindowsCloudFilesNativeApi nativeApi,
            string? tempDirectory = null,
            IWindowsCloudFilesDiagnostics? diagnostics = null,
            Func<Guid, IProgress<SyncTransferProgress>?>? transferProgressFactory = null,
            SyncPairRunnerRetryOptions? downloadRetryOptions = null)
        {
            _contentProvider = contentProvider ?? throw new ArgumentNullException(nameof(contentProvider));
            _nativeApi = nativeApi ?? throw new ArgumentNullException(nameof(nativeApi));
            _diagnostics = diagnostics ?? WindowsCloudFilesDiagnostics.Shared;
            _operationExecutor = new WindowsCloudFilesNativeOperationExecutor(_diagnostics, Thread.Sleep);
            _transferProgressFactory = transferProgressFactory ?? (_ => null);
            _downloadRetryOptions = (downloadRetryOptions ?? SyncPairRunnerRetryOptions.Default).Normalize();
            _tempDirectory = string.IsNullOrWhiteSpace(tempDirectory)
                ? Path.Combine(Path.GetTempPath(), "CottonSyncCloudFiles")
                : tempDirectory;
        }

        public async Task HandleFetchDataAsync(
            WindowsCloudFilesFetchDataRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            WindowsCloudFilesPlaceholderIdentity? identity = null;
            string? tempPath = null;
            IProgress<SyncTransferProgress>? transferProgress = null;

            try
            {
                identity = WindowsCloudFilesPlaceholderIdentity.Parse(request.FileIdentity);
                RecordHydrationRequestIfProcessInfoExists(request, identity);
                if (await TryTransferPreparedContentAsync(request, identity, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                if (await TryHandleVerifiedRangeFetchAsync(request, identity, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                tempPath = CreateTempPath();
                Directory.CreateDirectory(Path.GetDirectoryName(tempPath)!);
                await using FileStream stream = new(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    TransferBufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);

                transferProgress = _transferProgressFactory(identity.SyncPairId);
                WindowsCloudFilesProviderProgressReporter providerProgress = new(
                    _nativeApi, request, transferProgress, cancellationToken);
                await DownloadWithRetryAsync(
                    identity, stream,
                    () => _contentProvider.DownloadAsync(identity, stream, providerProgress, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
                await ValidateDownloadedContentAsync(identity, stream, cancellationToken).ConfigureAwait(false);
                await TransferRequestedRangeAsync(request, stream, cancellationToken).ConfigureAwait(false);
                TryMarkInSync(request, identity, stream.Length);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                _diagnostics.Record(
                    "hydrate",
                    "failed",
                    identity?.SyncPairId.ToString(),
                    null,
                    identity?.RelativePath ?? request.NormalizedPath,
                    exception.Message);
                _nativeApi.TransferData(WindowsCloudFilesTransferData.Failure(request));
            }
            finally
            {
                CompleteTransferProgress(transferProgress);
                if (tempPath is not null)
                {
                    TryDeleteTempFile(tempPath);
                }
            }
        }

        private void RecordHydrationRequestIfProcessInfoExists(
            WindowsCloudFilesFetchDataRequest request,
            WindowsCloudFilesPlaceholderIdentity identity)
        {
            if (request.ProcessInfo is null)
            {
                return;
            }

            _diagnostics.Record(
                "hydrate",
                "requested",
                identity.SyncPairId.ToString(),
                null,
                identity.RelativePath,
                FormatHydrationRequestDetails(request));
        }

        public void CancelFetchData(WindowsCloudFilesCancelFetchDataRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
        }

        public Task HandleDehydrateAsync(
            WindowsCloudFilesDehydrateRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            WindowsCloudFilesPlaceholderIdentity? identity = null;
            try
            {
                identity = WindowsCloudFilesPlaceholderIdentity.Parse(request.FileIdentity);
                _nativeApi.AcknowledgeDehydrate(WindowsCloudFilesAckDehydrateData.Success(request));
                _diagnostics.Record(
                    "dehydrate",
                    "allowed",
                    identity.SyncPairId.ToString(),
                    null,
                    identity.RelativePath,
                    "Reason: " + request.Reason + ".");
            }
            catch (Exception exception)
            {
                _diagnostics.Record(
                    "dehydrate",
                    "failed",
                    identity?.SyncPairId.ToString(),
                    null,
                    identity?.RelativePath ?? request.NormalizedPath,
                    exception.Message);
                _nativeApi.AcknowledgeDehydrate(WindowsCloudFilesAckDehydrateData.Failure(request));
            }

            return Task.CompletedTask;
        }

        public void NotifyDehydrateCompleted(WindowsCloudFilesDehydrateCompletionNotification notification)
        {
            ArgumentNullException.ThrowIfNull(notification);
            WindowsCloudFilesPlaceholderIdentity? identity = null;
            try
            {
                identity = WindowsCloudFilesPlaceholderIdentity.Parse(notification.FileIdentity);
            }
            catch
            {
            }

            _diagnostics.Record(
                "dehydrate",
                "completed",
                identity?.SyncPairId.ToString(),
                null,
                identity?.RelativePath ?? notification.NormalizedPath,
                "Reason: " + notification.Reason + "; was hydrated: " + notification.WasHydrated + ".");
        }

        private async Task ValidateDownloadedContentAsync(
            WindowsCloudFilesPlaceholderIdentity identity,
            FileStream stream,
            CancellationToken cancellationToken)
        {
            if (identity.SizeBytes >= 0 && stream.Length != identity.SizeBytes)
            {
                throw new InvalidOperationException("Downloaded cloud-file content size does not match the placeholder identity.");
            }

            if (string.IsNullOrWhiteSpace(identity.ContentHash))
            {
                return;
            }

            stream.Position = 0;
            byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            string actualHash = Convert.ToHexStringLower(hash);
            if (!string.Equals(actualHash, identity.ContentHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Downloaded cloud-file content hash does not match the placeholder identity.");
            }
        }

        private async Task<bool> TryHandleVerifiedRangeFetchAsync(
            WindowsCloudFilesFetchDataRequest request,
            WindowsCloudFilesPlaceholderIdentity identity,
            CancellationToken cancellationToken)
        {
            if (_contentProvider is not IWindowsCloudFilesVerifiedRangeContentProvider rangeProvider)
            {
                return false;
            }

            long fileSize = ResolveExpectedFileSize(request, identity);
            (long start, long length) = WindowsCloudFilesTransferRangeResolver.Resolve(request, fileSize);
            if (length == 0 || RequestedRangeCoversFullFile(request, fileSize))
            {
                return false;
            }

            string tempPath = CreateTempPath();
            Directory.CreateDirectory(Path.GetDirectoryName(tempPath)!);
            IProgress<SyncTransferProgress>? transferProgress = null;
            try
            {
                await using FileStream stream = new(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    TransferBufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);

                transferProgress = _transferProgressFactory(identity.SyncPairId);
                WindowsCloudFilesProviderProgressReporter providerProgress = new(
                    _nativeApi, request, transferProgress, cancellationToken);
                await DownloadWithRetryAsync(
                    identity, stream,
                    () => rangeProvider.DownloadVerifiedRangeAsync(identity, stream, start, length, providerProgress, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
                if (stream.Length != length)
                {
                    throw new InvalidOperationException("Downloaded cloud-file range size does not match the requested range.");
                }

                await TransferStreamRangeAsync(request, stream, sourceOffset: 0, destinationOffset: start, length, cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }
            finally
            {
                CompleteTransferProgress(transferProgress);
                TryDeleteTempFile(tempPath);
            }
        }

        private async Task TransferRequestedRangeAsync(
            WindowsCloudFilesFetchDataRequest request,
            FileStream stream,
            CancellationToken cancellationToken)
        {
            (long start, long remaining) = WindowsCloudFilesTransferRangeResolver.Resolve(request, stream.Length);
            if (remaining == 0)
            {
                _nativeApi.TransferData(WindowsCloudFilesTransferData.Success(request, [], start, 0));
                return;
            }

            await TransferStreamRangeAsync(request, stream, start, start, remaining, cancellationToken).ConfigureAwait(false);
        }

        private async Task TransferStreamRangeAsync(
            WindowsCloudFilesFetchDataRequest request,
            Stream stream,
            long sourceOffset,
            long destinationOffset,
            long length,
            CancellationToken cancellationToken)
        {
            stream.Position = sourceOffset;
            long remaining = length;

            byte[] readBuffer = new byte[Math.Min(TransferBufferSize, Math.Max(1, remaining))];
            long offset = destinationOffset;

            while (remaining > 0)
            {
                int requested = (int)Math.Min(readBuffer.Length, remaining);
                int read = await stream.ReadAsync(readBuffer.AsMemory(0, requested), cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Downloaded cloud-file content ended before the requested range was hydrated.");
                }

                byte[] transferBuffer = read == readBuffer.Length
                    ? readBuffer.ToArray()
                    : readBuffer.AsSpan(0, read).ToArray();
                _nativeApi.TransferData(WindowsCloudFilesTransferData.Success(request, transferBuffer, offset, read));
                offset += read;
                remaining -= read;
            }
        }

        private void TryMarkInSync(
            WindowsCloudFilesFetchDataRequest request,
            WindowsCloudFilesPlaceholderIdentity identity,
            long fileSize)
        {
            if (string.IsNullOrWhiteSpace(request.NormalizedPath)
                || !RequestedRangeCoversFullFile(request, fileSize))
            {
                return;
            }

            try
            {
                _operationExecutor.ExecuteWithTransientPathRetry(
                    () =>
                    {
                        _nativeApi.SetInSyncState(request.NormalizedPath);
                        WindowsCloudFilesPlaceholderState state = _nativeApi.GetPlaceholderState(request.NormalizedPath);
                        if (!state.HasFlag(WindowsCloudFilesPlaceholderState.InSync))
                        {
                            throw new InvalidOperationException(
                                "Windows Cloud Files placeholder did not report in-sync state after hydration. State: "
                                + state
                                + ".");
                        }
                    },
                    "hydrate-in-sync",
                    identity.SyncPairId.ToString(),
                    null,
                    identity.RelativePath);
            }
            catch (WindowsCloudFilesNativeException exception)
                when (exception.IsMissingPath)
            {
                _diagnostics.Record(
                    "hydrate-in-sync",
                    "deferred",
                    identity.SyncPairId.ToString(),
                    null,
                    identity.RelativePath,
                    "Windows Cloud Files temporarily hid the placeholder path after hydration.",
                    exception.HResult);
            }
            catch (Exception exception)
            {
                _diagnostics.Record(
                    "hydrate-in-sync",
                    "failed",
                    identity.SyncPairId.ToString(),
                    null,
                    identity.RelativePath,
                    exception.Message);
            }
        }

        private static bool RequestedRangeCoversFullFile(WindowsCloudFilesFetchDataRequest request, long fileSize)
        {
            return WindowsCloudFilesTransferRangeResolver.CoversFullFile(request, fileSize);
        }

        private static long ResolveExpectedFileSize(
            WindowsCloudFilesFetchDataRequest request,
            WindowsCloudFilesPlaceholderIdentity identity)
        {
            if (identity.SizeBytes >= 0)
            {
                return identity.SizeBytes;
            }

            return request.FileSizeBytes;
        }

        private string CreateTempPath()
        {
            return Path.Combine(_tempDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        }

        private static void TryDeleteTempFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
