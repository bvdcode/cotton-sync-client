// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        private class BusyLocalWriter(params string[] busyPaths) : ILocalFileSyncWriter
        {
            private readonly HashSet<string> _busyPaths = new(busyPaths, StringComparer.OrdinalIgnoreCase);
            private readonly AtomicLocalFileSyncWriter _writer = new();

            public void Release()
            {
                _busyPaths.Clear();
            }

            public Task<LocalFileWriteResult> WriteFileAsync(
                string rootPath,
                string relativePath,
                Func<Stream, CancellationToken, Task> writeContentAsync,
                DateTime? lastWriteUtc = null,
                string? expectedLocalContentHash = null,
                CancellationToken cancellationToken = default)
            {
                return _writer.WriteFileAsync(
                    rootPath, relativePath, writeContentAsync, lastWriteUtc, expectedLocalContentHash, cancellationToken);
            }

            public Task DeleteFileAsync(
                string rootPath,
                string relativePath,
                LocalFileSnapshot? expectedLocalFile,
                CancellationToken cancellationToken = default)
            {
                ThrowIfBusy(rootPath, relativePath);
                return _writer.DeleteFileAsync(rootPath, relativePath, expectedLocalFile, cancellationToken);
            }

            public Task MoveFileAsync(
                string rootPath,
                string sourceRelativePath,
                string targetRelativePath,
                CancellationToken cancellationToken = default)
            {
                ThrowIfBusy(rootPath, sourceRelativePath);
                return _writer.MoveFileAsync(rootPath, sourceRelativePath, targetRelativePath, cancellationToken);
            }

            public Task CreateDirectoryAsync(
                string rootPath, string relativePath, CancellationToken cancellationToken = default)
            {
                return _writer.CreateDirectoryAsync(rootPath, relativePath, cancellationToken);
            }

            public Task MoveDirectoryAsync(
                string rootPath,
                string sourceRelativePath,
                string targetRelativePath,
                CancellationToken cancellationToken = default)
            {
                ThrowIfBusy(rootPath, sourceRelativePath);
                return _writer.MoveDirectoryAsync(rootPath, sourceRelativePath, targetRelativePath, cancellationToken);
            }

            public Task DeleteDirectoryAsync(
                string rootPath, string relativePath, CancellationToken cancellationToken = default)
            {
                ThrowIfBusy(rootPath, relativePath);
                return _writer.DeleteDirectoryAsync(rootPath, relativePath, cancellationToken);
            }

            public string CreateConflictRelativePath(string rootPath, string relativePath, DateTime timestampUtc)
            {
                return _writer.CreateConflictRelativePath(rootPath, relativePath, timestampUtc);
            }

            private void ThrowIfBusy(string rootPath, string relativePath)
            {
                string key = SyncPath.ToKey(relativePath);
                if (_busyPaths.Any(path => SyncPathOperations.IsSameOrDescendantPathKey(SyncPath.ToKey(path), key)))
                {
                    throw new LocalFileUnavailableException(
                        relativePath,
                        Path.Combine(rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar)),
                        new IOException("The process cannot access the file because it is being used by another process."));
                }
            }
        }
    }
}
