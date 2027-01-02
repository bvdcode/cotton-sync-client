// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Remote;
using Cotton.Sync.State;
using static Cotton.Sync.HeldSyncPaths;
using static Cotton.Sync.SyncFileStateEvaluator;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal static class MissingLocalFolders
    {
        // A partial scan cannot tell where a known folder went, so its old location must stay empty.
        public static HashSet<string> Find(SyncRunContext context)
        {
            HashSet<string> missing = new(StringComparer.OrdinalIgnoreCase);
            if (context.Options.Scope.IsFull || context.Options.RestoreMissingLocalFiles)
            {
                return missing;
            }

            HashSet<string> removed = BuildExactScopedPathKeys(
                    context.Options.Scope.LocalDeletedPaths.Concat(
                        context.Options.Scope.LocalRenames.Select(static rename => rename.SourcePath)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach ((string key, SyncStateEntry state) in context.DirectoryStateByPath)
            {
                if (!context.LocalDirectoriesByPath.ContainsKey(key)
                    && context.RemoteDirectoriesByPath.TryGetValue(key, out RemoteDirectorySnapshot? remote)
                    && remote.Node.Id == state.RemoteNodeId
                    && !IsHeld(key, removed))
                {
                    missing.Add(key);
                }
            }

            return missing;
        }

        public static IReadOnlyList<string> DeferNewDirectories(SyncRunContext context, IReadOnlyList<string> directoryKeys)
        {
            HashSet<string> missing = Find(context);
            if (missing.Count == 0)
            {
                return directoryKeys;
            }

            List<string> remaining = [];
            foreach (string key in directoryKeys)
            {
                if (!context.DirectoryStateByPath.ContainsKey(key)
                    && !context.LocalDirectoriesByPath.ContainsKey(key)
                    && context.RemoteDirectoriesByPath.TryGetValue(key, out RemoteDirectorySnapshot? remote)
                    && IsHeld(key, missing))
                {
                    context.Result.RecordDeferredLocalPath(remote.RelativePath);
                    continue;
                }

                remaining.Add(key);
            }

            return remaining;
        }

        public static void DeferCloudFiles(SyncRunContext context)
        {
            HashSet<string> missing = Find(context);
            if (missing.Count == 0)
            {
                return;
            }

            IReadOnlySet<string> deletedKeys = BuildExactScopedPathKeys(context.Options.Scope.LocalDeletedPaths);
            foreach ((string key, RemoteFileSnapshot remote) in context.RemoteFilesByPath)
            {
                if (!context.LocalFilesByPath.ContainsKey(key)
                    && (!deletedKeys.Contains(key)
                        || !context.FileStateByPath.TryGetValue(key, out SyncStateEntry? state)
                        || !RemoteMatchesBaseline(remote.File, state))
                    && IsHeld(key, missing))
                {
                    context.Result.RecordDeferredLocalPath(remote.RelativePath);
                }
            }
        }
    }
}
