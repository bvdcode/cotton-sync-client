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
            return Build(context.Options, key =>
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
            return Build(context.Options, key =>
                !context.LocalDirectoriesByPath.ContainsKey(key)
                && context.RemoteDirectoriesByPath.ContainsKey(key));
        }

        // Cloud changes share the scope with local events, so a missing local item alone does not prove a deletion.
        private static IReadOnlySet<string>? Build(SyncRunOptions options, Func<string, bool> isCloudDeletePlanned)
        {
            if (options.Scope.IsFull)
            {
                return null;
            }

            IReadOnlySet<string> keys = BuildExactScopedPathKeys(options.Scope.LocalChangedPaths);
            if (options.RemoteChanges.IsEmpty)
            {
                return keys;
            }

            IReadOnlySet<string> removedKeys = BuildExactScopedPathKeys(
                options.Scope.LocalDeletedPaths.Concat(
                    options.Scope.LocalRenames.Select(static rename => rename.SourcePath)));
            return keys
                .Where(key => !isCloudDeletePlanned(key) || IsSameOrDescendantOfAny(key, removedKeys))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsSameOrDescendantOfAny(string key, IReadOnlySet<string> parentKeys)
        {
            for (string path = key; !string.IsNullOrEmpty(path); path = GetParentPath(path))
            {
                if (parentKeys.Contains(path))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
