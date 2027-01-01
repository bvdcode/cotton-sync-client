// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;

namespace Cotton.Sync.Local
{
    public partial class AtomicLocalFileSyncWriter
    {
        private static void CleanupDownloadAttempt(
            bool moved, string temporaryPath, string? previousPath, string? preservationRoot)
        {
            if (!moved && File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            if (previousPath is not null && preservationRoot is not null && !File.Exists(previousPath))
            {
                CleanupEmptyPreservationDirectories(previousPath, preservationRoot);
            }
        }

        private async Task<string?> FindConflictPathAsync(
            string fullRoot,
            string targetPath,
            string normalizedPath,
            string expectedLocalContentHash,
            CancellationToken cancellationToken)
        {
            if (Directory.Exists(targetPath))
            {
                throw new LocalFileUnavailableException(normalizedPath, targetPath, "a folder replaced the file before its download was applied.");
            }

            string contentHash = await LocalFileContentHasher.ComputeAsync(
                    targetPath, normalizedPath, progress: null, totalBytes: null, cancellationToken)
                .ConfigureAwait(false);
            return string.Equals(contentHash, expectedLocalContentHash, StringComparison.OrdinalIgnoreCase)
                ? null
                : CreateConflictRelativePath(fullRoot, normalizedPath, DateTime.UtcNow);
        }

        private static void ReplaceDownload(string temporaryPath, string previousPath, string targetPath, string normalizedPath)
        {
            try
            {
                if (Directory.Exists(targetPath))
                {
                    throw new IOException("The local download target is a directory.");
                }

                if (OperatingSystem.IsLinux())
                {
                    LinuxAtomicFileCommit.MoveNoReplace(temporaryPath, previousPath);
                    LinuxAtomicFileCommit.Exchange(previousPath, targetPath);
                }
                else
                {
                    File.Replace(temporaryPath, targetPath, previousPath);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Could not replace local download target '{0}': {1}", normalizedPath, exception.Message);
                throw new LocalFileUnavailableException(normalizedPath, targetPath, exception);
            }
        }

        private static void CommitNewDownload(string temporaryPath, string targetPath, string normalizedPath)
        {
            try
            {
                if (OperatingSystem.IsLinux())
                {
                    LinuxAtomicFileCommit.MoveNoReplace(temporaryPath, targetPath);
                }
                else
                {
                    File.Move(temporaryPath, targetPath, overwrite: false);
                }
            }
            catch (IOException exception) when (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                Trace.TraceWarning("Local download target '{0}' appeared before commit: {1}", normalizedPath, exception.Message);
                throw new LocalFileUnavailableException(
                    normalizedPath,
                    targetPath,
                    "a local item appeared while its remote version was downloading.");
            }
            catch (IOException exception) when (OperatingSystem.IsLinux())
            {
                Trace.TraceWarning("Could not commit local download target '{0}': {1}", normalizedPath, exception.Message);
                throw new LocalFileUnavailableException(normalizedPath, targetPath, exception);
            }
        }
    }
}
