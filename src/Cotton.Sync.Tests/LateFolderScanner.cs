// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    /// <summary>
    /// Misses one folder in the first complete scan, as if the folder moved while the scan was running.
    /// </summary>
    internal class LateFolderScanner(string folderPath) : LocalFileScanner, ILocalFileMetadataTreeLookupScanner
    {
        private bool _isScanned;

        async Task<LocalTreeLookupSnapshot> ILocalFileMetadataTreeLookupScanner.ScanTreeMetadataLookupsAsync(
            string rootPath,
            IProgress<LocalTreeScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            LocalTreeLookupSnapshot tree = await ScanTreeMetadataLookupsAsync(rootPath, progress, cancellationToken);
            if (!_isScanned)
            {
                _isScanned = true;
                RemoveFolder(tree.DirectoriesByPath);
                RemoveFolder(tree.FilesByPath);
            }
            return tree;
        }

        private void RemoveFolder<T>(Dictionary<string, T> entries)
        {
            string folder = SyncPath.ToKey(folderPath);
            foreach (string key in entries.Keys.Where(key => SyncPathOperations.IsSameOrDescendantPathKey(key, folder)).ToArray())
            {
                entries.Remove(key);
            }
        }
    }
}
