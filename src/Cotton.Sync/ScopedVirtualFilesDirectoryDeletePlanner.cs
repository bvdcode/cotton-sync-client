// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Remote;
using Cotton.Sync.State;
using static Cotton.Sync.SyncFileStateEvaluator;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal static class ScopedVirtualFilesDirectoryDeletePlanner
    {
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        public static ScopedVirtualFilesDirectoryDeletePlan? Build(
            SyncPair syncPair,
            SyncRunResult result,
            SyncRunOptions options,
            ScopedVirtualFilesDirectoryDeleteContext context)
        {
            if (syncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles)
            {
                return null;
            }

            IReadOnlySet<string> deletedKeys = BuildExactScopedPathKeys(options.Scope.LocalDeletedPaths);
            HashSet<string> rootKeys = FindRootKeys(context, options, deletedKeys);
            if (rootKeys.Count == 0)
            {
                return null;
            }

            Dictionary<string, ScopedVirtualFilesDirectoryDeleteRoot> subtrees = CollectSubtrees(context, rootKeys);
            HashSet<string> occupiedRootKeys = new(PathComparer);
            foreach (string key in context.LocalDirectoriesByPath.Keys.Concat(context.LocalFilesByPath.Keys))
            {
                if (FindContainingRoot(key, rootKeys) is { } rootKey)
                {
                    occupiedRootKeys.Add(rootKey);
                }
            }

            HashSet<string> directoryKeys = new(PathComparer);
            HashSet<string> fileKeys = new(PathComparer);
            HashSet<string> heldKeys = new(PathComparer);
            List<string> rootPaths = [];
            foreach (string rootKey in rootKeys.Order(PathComparer))
            {
                ScopedVirtualFilesDirectoryDeleteRoot root = subtrees[rootKey];
                subtrees.Remove(rootKey);
                bool explicitlyDeleted = deletedKeys.Contains(rootKey);
                string? issue = FindDeletionIssue(context, root, result,
                    occupiedRootKeys.Contains(rootKey), explicitlyDeleted && !options.DeleteRemotePermanently);
                if (issue is not null)
                {
                    if (explicitlyDeleted || HasReplacedDirectory(context, root))
                    {
                        heldKeys.UnionWith(root.DirectoryKeys);
                        heldKeys.UnionWith(root.FileKeys);
                        SyncActivityReporter.Record(result, options, SyncActivityKind.Skipped, root.RelativePath,
                            $"Kept “{root.RelativePath}” in Cotton Cloud. {issue} Check the folder online before removing it.",
                            requiresUserAction: true);
                    }

                    continue;
                }

                if (explicitlyDeleted || AreAllFilesPlannedForRemoteDeletion(context, root.FileKeys, deletedKeys))
                {
                    rootPaths.Add(root.RelativePath);
                    directoryKeys.UnionWith(root.DirectoryKeys.Where(context.RemoteDirectoriesByPath.ContainsKey));
                    fileKeys.UnionWith(root.FileKeys.Where(context.RemoteFilesByPath.ContainsKey));
                    heldKeys.UnionWith(root.DirectoryKeys.Where(key => !context.RemoteDirectoriesByPath.ContainsKey(key)));
                    heldKeys.UnionWith(root.FileKeys.Where(key => !context.RemoteFilesByPath.ContainsKey(key)));
                }
            }

            if (rootPaths.Count == 0 && heldKeys.Count == 0)
            {
                return null;
            }

            return new ScopedVirtualFilesDirectoryDeletePlan(
                rootPaths,
                directoryKeys,
                fileKeys,
                heldKeys);
        }

        private static HashSet<string> FindRootKeys(
            ScopedVirtualFilesDirectoryDeleteContext context, SyncRunOptions options, IReadOnlySet<string> deletedKeys)
        {
            HashSet<string> candidateKeys = context.DirectoryStateByPath.Keys
                .Where(key =>
                    (options.Scope.IsFull || deletedKeys.Contains(key))
                    && !context.LocalDirectoriesByPath.ContainsKey(key)
                    && context.RemoteDirectoriesByPath.ContainsKey(key))
                .ToHashSet(PathComparer);
            return candidateKeys
                .Where(candidate => FindContainingRoot(GetParentKey(candidate), candidateKeys) is null)
                .ToHashSet(PathComparer);
        }

        private static string? FindContainingRoot(string? key, IReadOnlySet<string> roots)
        {
            for (; key is not null; key = GetParentKey(key))
            {
                if (roots.Contains(key))
                {
                    return key;
                }
            }

            return null;
        }

        private static string? GetParentKey(string key)
        {
            int separator = key.LastIndexOf('/');
            return separator < 0 ? null : key[..separator];
        }

        private static bool HasReplacedDirectory(
            ScopedVirtualFilesDirectoryDeleteContext context, ScopedVirtualFilesDirectoryDeleteRoot root)
        {
            return root.DirectoryKeys.Any(key =>
                context.DirectoryStateByPath.TryGetValue(key, out SyncStateEntry? state)
                && context.RemoteDirectoriesByPath.TryGetValue(key, out RemoteDirectorySnapshot? remote)
                && state.RemoteNodeId != remote.Node.Id);
        }

        private static bool AreAllFilesPlannedForRemoteDeletion(
            ScopedVirtualFilesDirectoryDeleteContext context,
            IEnumerable<string> fileKeys,
            IReadOnlySet<string> deletedKeys)
        {
            return fileKeys.All(key => SyncDeletePlanner.GetPlannedDeleteDirection(
                context.FileStateByPath[key],
                local: null,
                context.RemoteFilesByPath[key],
                exactLocalDelete: deletedKeys.Contains(key)) == SyncDeleteDirection.Remote);
        }

        private static Dictionary<string, ScopedVirtualFilesDirectoryDeleteRoot> CollectSubtrees(
            ScopedVirtualFilesDirectoryDeleteContext context, IReadOnlySet<string> rootKeys)
        {
            Dictionary<string, ScopedVirtualFilesDirectoryDeleteRoot> subtrees = rootKeys.ToDictionary(
                key => key,
                key => new ScopedVirtualFilesDirectoryDeleteRoot(
                    context.DirectoryStateByPath[key].RelativePath, new(PathComparer), new(PathComparer)),
                PathComparer);
            AddPaths(context.DirectoryStateByPath.Keys.Concat(context.RemoteDirectoriesByPath.Keys), static root => root.DirectoryKeys);
            AddPaths(context.FileStateByPath.Keys.Concat(context.RemoteFilesByPath.Keys), static root => root.FileKeys);
            return subtrees;

            void AddPaths(IEnumerable<string> keys, Func<ScopedVirtualFilesDirectoryDeleteRoot, HashSet<string>> select)
            {
                foreach (string key in keys)
                {
                    if (FindContainingRoot(key, rootKeys) is { } rootKey)
                    {
                        select(subtrees[rootKey]).Add(key);
                    }
                }
            }
        }

        private static string? FindDeletionIssue(
            ScopedVirtualFilesDirectoryDeleteContext context, ScopedVirtualFilesDirectoryDeleteRoot root,
            SyncRunResult result, bool hasLocalItems, bool allowAlreadyRemoved)
        {
            if (hasLocalItems)
            {
                return "Some items are still on this device.";
            }

            string? missingPath = null;
            foreach (string key in root.DirectoryKeys)
            {
                if (!context.RemoteDirectoriesByPath.TryGetValue(key, out RemoteDirectorySnapshot? directory))
                {
                    missingPath ??= context.DirectoryStateByPath[key].RelativePath;
                    continue;
                }

                if (directory.HasCompleteChildListing is false)
                {
                    return $"Could not verify all items in “{directory.RelativePath}”.";
                }

                allowAlreadyRemoved &= directory.HasCompleteChildListing is true;
                if (!context.DirectoryStateByPath.TryGetValue(key, out SyncStateEntry? state)
                    || state.RemoteNodeId != directory.Node.Id)
                {
                    return $"The cloud folder “{directory.RelativePath}” is new or was replaced.";
                }
            }

            return FindFileIssue(context, root, result, allowAlreadyRemoved, missingPath);
        }

        private static string? FindFileIssue(
            ScopedVirtualFilesDirectoryDeleteContext context, ScopedVirtualFilesDirectoryDeleteRoot root,
            SyncRunResult result, bool allowAlreadyRemoved, string? missingPath)
        {
            foreach (string key in root.FileKeys)
            {
                context.FileStateByPath.TryGetValue(key, out SyncStateEntry? state);
                context.RemoteFilesByPath.TryGetValue(key, out RemoteFileSnapshot? remote);
                string? issue = FindTrackedFileIssue(state, remote, result);
                if (issue is not null)
                {
                    return issue;
                }

                if (remote is null)
                {
                    missingPath ??= context.FileStateByPath[key].RelativePath;
                }
            }

            return missingPath is not null && !allowAlreadyRemoved ? $"Could not verify “{missingPath}”." : null;
        }

        private static string? FindTrackedFileIssue(SyncStateEntry? state, RemoteFileSnapshot? remote, SyncRunResult result)
        {
            if (state is not null && result.IsLocalPathDeferred(state.RelativePath))
            {
                return $"Could not confirm where “{state.RelativePath}” moved.";
            }

            if (state is not null && HasDivergedContent(state))
            {
                return $"Local and cloud versions of “{state.RelativePath}” differed at the last sync.";
            }

            if (remote is not null && !MatchesTrackedFile(remote, state))
            {
                return $"The cloud file “{remote.RelativePath}” is new or changed.";
            }

            return null;
        }

        private static bool HasDivergedContent(SyncStateEntry state) =>
            !string.IsNullOrWhiteSpace(state.LocalContentHash)
            && !ContentMatches(state.LocalContentHash, state.RemoteContentHash);

        private static bool MatchesTrackedFile(RemoteFileSnapshot remote, SyncStateEntry? state) =>
            state is not null && state.RemoteFileId == remote.File.Id && RemoteMatchesBaseline(remote.File, state);
    }
}
