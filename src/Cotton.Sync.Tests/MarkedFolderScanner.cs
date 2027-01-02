// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    /// <summary>
    /// Leaves out the contents of marked folders unless they were requested, as the scan of changed paths does on Windows.
    /// </summary>
    internal class MarkedFolderScanner(params string[] markedFolders) : LocalFileScanner, ILocalFileMetadataPathLookupScanner
    {
        async Task<LocalTreeLookupSnapshot> ILocalFileMetadataPathLookupScanner.ScanPathMetadataLookupsAsync(
            string rootPath,
            IReadOnlyCollection<string> relativePaths,
            IProgress<LocalTreeScanProgress>? progress,
            bool includeDirectoryDescendants,
            CancellationToken cancellationToken)
        {
            LocalTreeLookupSnapshot tree = await ScanPathMetadataLookupsAsync(
                rootPath, relativePaths, progress, includeDirectoryDescendants, cancellationToken);
            RemoveUnrequested(tree.DirectoriesByPath, relativePaths);
            RemoveUnrequested(tree.FilesByPath, relativePaths);
            return tree;
        }

        private void RemoveUnrequested<T>(Dictionary<string, T> entries, IReadOnlyCollection<string> requestedPaths)
        {
            string[] requested = requestedPaths.Select(SyncPath.ToKey).ToArray();
            foreach (string key in entries.Keys.ToArray())
            {
                if (markedFolders.Any(folder => key.StartsWith(SyncPath.ToKey(folder) + "/", StringComparison.OrdinalIgnoreCase))
                    && !requested.Any(path => string.Equals(path, key, StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith(key + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    entries.Remove(key);
                }
            }
        }
    }
}
