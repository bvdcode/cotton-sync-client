// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;

namespace Cotton.Sync.Local
{
    public partial class AtomicLocalFileSyncWriter
    {
        /// <inheritdoc />
        public Task CreateDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedPath = NormalizeWritablePath(relativePath);
            string fullRoot = Path.GetFullPath(rootPath);
            Directory.CreateDirectory(Path.Combine(fullRoot, normalizedPath.Replace('/', Path.DirectorySeparatorChar)));
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task MoveDirectoryAsync(
            string rootPath,
            string sourceRelativePath,
            string targetRelativePath,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedSourcePath = NormalizeWritablePath(sourceRelativePath);
            string normalizedTargetPath = NormalizeWritablePath(targetRelativePath);
            string fullRoot = Path.GetFullPath(rootPath);
            string sourcePath = Path.Combine(
                fullRoot,
                normalizedSourcePath.Replace('/', Path.DirectorySeparatorChar));
            string targetPath = Path.Combine(
                fullRoot,
                normalizedTargetPath.Replace('/', Path.DirectorySeparatorChar));
            if (!TryGetExistingAttributes(sourcePath, out FileAttributes sourceAttributes))
            {
                throw new LocalFileUnavailableException(normalizedSourcePath, sourcePath, "the local folder disappeared before its move was applied.");
            }

            if ((sourceAttributes & FileAttributes.Directory) == 0)
            {
                throw new LocalFileUnavailableException(normalizedSourcePath, sourcePath, "a file replaced the folder before its move was applied.");
            }

            bool samePathIgnoringCase = string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase);
            if (!samePathIgnoringCase && TryGetExistingAttributes(targetPath, out _))
            {
                throw new LocalFileUnavailableException(normalizedTargetPath, targetPath, "a local item appeared before the move was applied.");
            }

            string? targetParent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetParent))
            {
                Directory.CreateDirectory(targetParent);
            }

            if (samePathIgnoringCase)
            {
                if (string.Equals(sourcePath, targetPath, StringComparison.Ordinal))
                {
                    return Task.CompletedTask;
                }

                Relocate(normalizedSourcePath, sourcePath, () => ChangeDirectoryCasing(sourcePath, targetPath));
                return Task.CompletedTask;
            }

            Relocate(normalizedSourcePath, sourcePath, () => Directory.Move(sourcePath, targetPath));
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task DeleteDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedPath = NormalizeWritablePath(relativePath);
            string fullRoot = Path.GetFullPath(rootPath);
            string targetPath = Path.Combine(fullRoot, normalizedPath.Replace('/', Path.DirectorySeparatorChar));
            if (!TryGetExistingAttributes(targetPath, out FileAttributes attributes))
            {
                return Task.CompletedTask;
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                throw new LocalFileUnavailableException(normalizedPath, targetPath, "a file replaced the folder before its remote deletion was applied.");
            }

            string preservedPath = CreateDeletedPath(fullRoot, normalizedPath, out string preservationRoot);
            string? preservedParentDirectory = Path.GetDirectoryName(preservedPath);
            if (!string.IsNullOrWhiteSpace(preservedParentDirectory))
            {
                SyncMetadataDirectory.Ensure(fullRoot);
                Directory.CreateDirectory(preservedParentDirectory);
            }

            try
            {
                Relocate(normalizedPath, targetPath, () => Directory.Move(targetPath, preservedPath));
            }
            finally
            {
                if (!Directory.Exists(preservedPath))
                {
                    CleanupEmptyPreservationDirectories(preservedPath, preservationRoot);
                }
            }

            return Task.CompletedTask;
        }

        private static void ChangeDirectoryCasing(string sourcePath, string targetPath)
        {
            string temporaryPath = Path.Combine(
                Path.GetDirectoryName(sourcePath)!,
                ".cotton-sync-case-rename-" + Guid.NewGuid().ToString("N"));
            Directory.Move(sourcePath, temporaryPath);
            try
            {
                Directory.Move(temporaryPath, targetPath);
            }
            catch
            {
                if (!Directory.Exists(sourcePath) && Directory.Exists(temporaryPath))
                {
                    Directory.Move(temporaryPath, sourcePath);
                }

                throw;
            }
        }
    }
}
