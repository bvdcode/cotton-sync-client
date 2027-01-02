// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal static class ScopedDeleteKeys
    {
        public static IReadOnlySet<string>? ForFiles(SyncRunContext context)
        {
            return Build(context, key =>
                !context.LocalFilesByPath.ContainsKey(key)
                && context.FileStateByPath.TryGetValue(key, out SyncStateEntry? state)
                && SyncDeletePlanner.GetPlannedDeleteDirection(
                    state,
                    local: null,
                    context.RemoteFilesByPath.GetValueOrDefault(key),
                    exactLocalDelete: false) == SyncDeleteDirection.Remote);
        }

        public static IReadOnlySet<string>? ForDirectories(SyncRunContext context)
        {
            return Build(context, key =>
                !context.LocalDirectoriesByPath.ContainsKey(key)
                && context.RemoteDirectoriesByPath.ContainsKey(key));
        }

        // Cloud changes share the scope with local events, so a missing local item alone does not prove a deletion.
        private static IReadOnlySet<string>? Build(SyncRunContext context, Func<string, bool> isCloudDeletePlanned)
        {
            SyncRunScope scope = context.Options.Scope;
            if (scope.IsFull)
            {
                return null;
            }

            IReadOnlySet<string> keys = BuildExactScopedPathKeys(scope.LocalChangedPaths);
            HashSet<string> removedKeys = LocalRemovals.Find(scope, context.LocalDirectoriesByPath);
            return keys
                .Where(key => !isCloudDeletePlanned(key) || HeldSyncPaths.IsHeld(key, removedKeys))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }
}
