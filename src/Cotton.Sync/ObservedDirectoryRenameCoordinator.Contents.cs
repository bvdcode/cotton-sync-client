// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync
{
    internal partial class ObservedDirectoryRenameCoordinator
    {
        // Changes inside a folder are reported under the name it had then, so they are looked up where it is now.
        private async Task FollowEarlierChangesAsync(SyncRunContext context, string sourcePath, string targetPath)
        {
            SyncRunScope scope = context.Options.Scope.FollowFolder(
                FindEarlierPaths(context.Options.Scope, sourcePath, targetPath), targetPath);
            string[] followed = scope.LocalChangedPaths
                .Except(context.Options.Scope.LocalChangedPaths, StringComparer.OrdinalIgnoreCase).ToArray();
            if (followed.Length == 0)
            {
                return;
            }

            context.Options = context.Options.WithScope(scope);
            if (scope.IsFull || localScanner is null)
            {
                return;
            }

            LocalTreeLookupSnapshot local = await localScanner.ScanPathMetadataLookupsAsync(
                context.SyncPair.LocalRootPath, followed, progress: null,
                includeDirectoryDescendants: true, context.CancellationToken).ConfigureAwait(false);
            AddLocalItems(context, local);
        }

        // The scan of changed paths skips the contents of marked folders, which are all new when the folder is not tracked.
        private async Task<bool> ScanUnknownDirectoriesAsync(
            SyncRunContext context, Dictionary<Guid, string> candidates, List<SyncStateEntry> sources)
        {
            if (context.Options.Scope.IsFull || folderScanner is null)
            {
                return false;
            }

            int initialCount = context.LocalDirectoriesByPath.Count;
            HashSet<Guid> known = sources.Select(static source => source.RemoteNodeId).OfType<Guid>().ToHashSet();
            foreach ((Guid id, string key) in candidates)
            {
                if (known.Contains(id) || context.DirectoryStateByPath.ContainsKey(key))
                {
                    continue;
                }

                LocalTreeLookupSnapshot contents = await folderScanner.ScanFolderContentsAsync(
                    context.SyncPair.LocalRootPath, context.LocalDirectoriesByPath[key].RelativePath,
                    context.CancellationToken).ConfigureAwait(false);
                AddLocalItems(context, contents);
            }
            return context.LocalDirectoriesByPath.Count != initialCount;
        }

        private static void AddLocalItems(SyncRunContext context, LocalTreeLookupSnapshot local)
        {
            foreach ((string key, LocalDirectorySnapshot directory) in local.DirectoriesByPath)
            {
                context.LocalDirectoriesByPath.TryAdd(key, directory);
            }
            foreach ((string key, LocalFileSnapshot file) in local.FilesByPath)
            {
                context.LocalFilesByPath.TryAdd(key, file);
            }
        }

        private static List<string> FindEarlierPaths(SyncRunScope scope, string sourcePath, string targetPath)
        {
            List<string> paths = [sourcePath];
            foreach (LocalPathRename rename in scope.LocalRenames)
            {
                if (string.Equals(SyncPath.Normalize(rename.SourcePath), paths[^1], StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(SyncPath.Normalize(rename.TargetPath));
                }
            }

            paths.RemoveAll(path => string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase));
            return paths;
        }
    }
}
