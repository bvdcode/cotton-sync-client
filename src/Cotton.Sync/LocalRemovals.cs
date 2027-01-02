// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal static class LocalRemovals
    {
        // A folder that exists again under a removed name says nothing about the contents of the new folder.
        public static HashSet<string> Find(
            SyncRunScope scope, IReadOnlyDictionary<string, LocalDirectorySnapshot> localDirectories)
        {
            return BuildExactScopedPathKeys(
                    scope.LocalDeletedPaths.Concat(scope.LocalRenames.Select(static rename => rename.SourcePath)))
                .Where(key => !localDirectories.ContainsKey(key))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }
}
