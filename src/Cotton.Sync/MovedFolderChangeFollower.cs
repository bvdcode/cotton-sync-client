// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync
{
    internal class MovedFolderChangeFollower(
        ILocalFileMetadataPathLookupScanner? localScanner,
        AppliedFolderMoves appliedMoves)
    {
        // A request may still name changes inside a folder at the place it had before an earlier pass moved it.
        public async Task<SyncRunOptions> FollowAsync(SyncPair syncPair, SyncRunOptions options, CancellationToken cancellationToken)
        {
            SyncRunScope scope = options.Scope;
            if (scope.IsFull || localScanner is null
                || syncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles)
            {
                return options;
            }

            Dictionary<string, IReadOnlyCollection<string>> targetsByFolder = scope.LocalChangedPaths
                .Select(SyncPathOperations.GetParentPath).Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static folder => folder, folder => appliedMoves.FindLaterPaths(syncPair.SyncPairId, folder),
                    StringComparer.OrdinalIgnoreCase);
            var candidates = scope.LocalChangedPaths
                .Select(static path => (Path: path, Folder: SyncPathOperations.GetParentPath(path)))
                .SelectMany(item => targetsByFolder[item.Folder].Select(target => (item.Path, item.Folder, Target: target,
                    MovedPath: SyncPathOperations.ReplacePathPrefix(item.Path, item.Folder, target))))
                .ToList();
            if (candidates.Count == 0)
            {
                return options;
            }

            LocalTreeLookupSnapshot local = await localScanner.ScanPathMetadataLookupsAsync(
                syncPair.LocalRootPath,
                candidates.SelectMany(static item => new[] { item.Path, item.MovedPath })
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                progress: null, includeDirectoryDescendants: false, cancellationToken).ConfigureAwait(false);
            HashSet<string> deleted = new(scope.LocalDeletedPaths, StringComparer.OrdinalIgnoreCase);
            foreach ((string folder, string target) in candidates
                .Where(item => !Exists(item.Path) && Exists(item.MovedPath) != deleted.Contains(item.Path))
                .Select(static item => (item.Folder, item.Target)).Distinct())
            {
                scope = scope.FollowFolder([folder], target);
            }
            return ReferenceEquals(scope, options.Scope) ? options : options.WithScope(scope);

            bool Exists(string path)
            {
                string key = SyncPath.ToKey(path);
                return local.FilesByPath.ContainsKey(key) || local.DirectoriesByPath.ContainsKey(key);
            }
        }
    }
}
