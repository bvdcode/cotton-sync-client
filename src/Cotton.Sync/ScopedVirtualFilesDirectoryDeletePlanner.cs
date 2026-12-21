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
            List<string> candidateKeys = context.DirectoryStateByPath.Keys
                .Where(key =>
                    (options.Scope.IsFull || deletedKeys.Contains(key))
                    && !context.LocalDirectoriesByPath.ContainsKey(key)
                    && context.RemoteDirectoriesByPath.ContainsKey(key))
                .ToList();
            string[] rootKeys = candidateKeys
                .Where(candidate => candidateKeys.All(other =>
                    PathComparer.Equals(candidate, other)
                    || !IsSameOrDescendantPathKey(candidate, other)))
                .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (rootKeys.Length == 0)
            {
                return null;
            }

            HashSet<string> directoryKeys = new(PathComparer);
            HashSet<string> fileKeys = new(PathComparer);
            HashSet<string> heldKeys = new(PathComparer);
            List<string> rootPaths = [];
            foreach (string rootKey in rootKeys)
            {
                ScopedVirtualFilesDirectoryDeleteRoot root = CollectSubtree(context, rootKey);
                bool explicitlyDeleted = deletedKeys.Contains(rootKey);
                string? issue = FindDeletionIssue(context, root, result, explicitlyDeleted && !options.DeleteRemotePermanently);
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

        private static ScopedVirtualFilesDirectoryDeleteRoot CollectSubtree(
            ScopedVirtualFilesDirectoryDeleteContext context, string rootKey)
        {
            HashSet<string> Collect(IEnumerable<string> tracked, IEnumerable<string> remote)
            {
                return tracked.Concat(remote).Where(key => IsSameOrDescendantPathKey(key, rootKey)).ToHashSet(PathComparer);
            }

            return new ScopedVirtualFilesDirectoryDeleteRoot(
                context.DirectoryStateByPath[rootKey].RelativePath,
                Collect(context.DirectoryStateByPath.Keys, context.RemoteDirectoriesByPath.Keys),
                Collect(context.FileStateByPath.Keys, context.RemoteFilesByPath.Keys));
        }

        private static string? FindDeletionIssue(
            ScopedVirtualFilesDirectoryDeleteContext context, ScopedVirtualFilesDirectoryDeleteRoot root,
            SyncRunResult result, bool allowAlreadyRemoved)
        {
            string rootKey = SyncPath.ToKey(root.RelativePath);
            if (context.LocalDirectoriesByPath.Keys.Any(key => IsSameOrDescendantPathKey(key, rootKey))
                || context.LocalFilesByPath.Keys.Any(key => IsSameOrDescendantPathKey(key, rootKey)))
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
                if (state is not null && result.IsLocalPathDeferred(key))
                {
                    return $"Could not confirm where “{state.RelativePath}” moved.";
                }
                if (state is not null && !string.IsNullOrWhiteSpace(state.LocalContentHash)
                    && !ContentMatches(state.LocalContentHash, state.RemoteContentHash))
                {
                    return $"Local and cloud versions of “{state.RelativePath}” differed at the last sync.";
                }

                if (!context.RemoteFilesByPath.TryGetValue(key, out RemoteFileSnapshot? remote))
                {
                    missingPath ??= context.FileStateByPath[key].RelativePath;
                    continue;
                }

                if (state is null || state.RemoteFileId != remote.File.Id || !RemoteMatchesBaseline(remote.File, state))
                {
                    return $"The cloud file “{remote.RelativePath}” is new or changed.";
                }
            }

            return missingPath is not null && !allowAlreadyRemoved ? $"Could not verify “{missingPath}”." : null;
        }
    }
}
