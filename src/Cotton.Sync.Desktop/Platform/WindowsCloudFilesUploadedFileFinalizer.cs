// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesUploadedFileFinalizer(
        Func<WindowsCloudFilesUploadedFileFinalizationRequest, CancellationToken, Task<WindowsCloudFilesUploadedFileFinalizationResult>> finalizeUploadedFile,
        IWindowsCloudFilesDiagnostics diagnostics,
        ILocalFileSyncWriter localFiles,
        Func<string, long> readAvailableBytes)
    {
        public const string OperationName = "finalize-uploaded-file-placeholder";
        private const int CopyBufferSize = 1024 * 1024;
        private readonly ConcurrentDictionary<string, DateTime> _rewrittenFiles = new(StringComparer.OrdinalIgnoreCase);

        public async Task<WindowsCloudFilesUploadedFileFinalizationResult> FinalizeAsync(
            string syncPairId,
            string localRootPath,
            WindowsCloudFilesUploadFinalizationPreparation preparation,
            CancellationToken cancellationToken)
        {
            try
            {
                return await finalizeUploadedFile(preparation.Request, cancellationToken).ConfigureAwait(false);
            }
            catch (WindowsCloudFilesNativeException exception)
                when (WindowsCloudFilesNativeOperationExecutor.IsFileSystemLimitation(exception)
                    && CanRewrite(localRootPath, preparation))
            {
                Trace.TraceWarning(
                    "Rewriting {0} because NTFS cannot extend its file record: {1}",
                    preparation.NormalizedPath, exception.Message);
                diagnostics.Record(
                    OperationName,
                    "retrying",
                    syncPairId,
                    localRootPath,
                    preparation.NormalizedPath,
                    exception.Message,
                    exception.HResult);
            }

            await RewriteAsync(localRootPath, preparation, cancellationToken).ConfigureAwait(false);
            return await finalizeUploadedFile(preparation.Request, cancellationToken).ConfigureAwait(false);
        }

        private bool CanRewrite(string localRootPath, WindowsCloudFilesUploadFinalizationPreparation preparation)
        {
            WindowsCloudFilesUploadedFileFinalizationRequest request = preparation.Request;
            if (request.Mode != WindowsCloudFilesUploadedFileFinalizationMode.ConvertRegularFile
                || (_rewrittenFiles.TryGetValue(preparation.FullPlaceholderPath, out DateTime rewrittenVersion)
                    && rewrittenVersion == request.ExpectedLastWriteUtc))
            {
                return false;
            }

            return readAvailableBytes(localRootPath) > request.ExpectedSizeBytes;
        }

        private async Task RewriteAsync(
            string localRootPath,
            WindowsCloudFilesUploadFinalizationPreparation preparation,
            CancellationToken cancellationToken)
        {
            WindowsCloudFilesUploadedFileFinalizationRequest request = preparation.Request;
            EnsureNotOpenElsewhere(preparation.FullPlaceholderPath);
            _rewrittenFiles[preparation.FullPlaceholderPath] = request.ExpectedLastWriteUtc;
            await using FileStream source = new(
                preparation.FullPlaceholderPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                CopyBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            LocalFileWriteResult written = await localFiles.WriteFileAsync(
                    localRootPath,
                    preparation.NormalizedPath,
                    (target, token) => CopyVerifiedAsync(source, target, request, token),
                    request.ExpectedLastWriteUtc,
                    request.ExpectedContentHash,
                    cancellationToken)
                .ConfigureAwait(false);
            if (written.ConflictRelativePath is not null)
            {
                Trace.TraceWarning(
                    "{0} changed while it was being rewritten; the newer version is kept as {1}.",
                    preparation.NormalizedPath, written.ConflictRelativePath);
            }
        }

        private static void EnsureNotOpenElsewhere(string filePath)
        {
            using FileStream exclusive = new(filePath, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        private static async Task CopyVerifiedAsync(
            FileStream source,
            Stream target,
            WindowsCloudFilesUploadedFileFinalizationRequest request,
            CancellationToken cancellationToken)
        {
            target.SetLength(request.ExpectedSizeBytes);
            await source.CopyToAsync(target, CopyBufferSize, cancellationToken).ConfigureAwait(false);
            await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            target.Position = 0;
            byte[] hash = await SHA256.HashDataAsync(target, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(Convert.ToHexStringLower(hash), request.ExpectedContentHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("The rewritten copy does not match the uploaded file content.");
            }
        }
    }
}
