// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal partial class SyncLocalFileMoveCoordinator
    {
        // A renamed file whose new place is empty has moved on, and the event about that is still to come.
        private static void DeferMovesWithMissingTargets(
            SyncRunScope scope,
            SyncRunResult result,
            IReadOnlyList<KeyValuePair<string, SyncStateEntry>> moveSources,
            IReadOnlyDictionary<string, string> knownTargets,
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, SyncStateEntry> stateByPath)
        {
            if (scope.IsFull || knownTargets.Count == 0)
            {
                return;
            }

            HashSet<string> removed = BuildExactScopedPathKeys(
                    scope.LocalDeletedPaths.Concat(scope.LocalRenames.Select(static rename => rename.SourcePath)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, SyncStateEntry> source in moveSources)
            {
                if (stateByPath.ContainsKey(source.Key)
                    && knownTargets.TryGetValue(source.Key, out string? target)
                    && !localByPath.ContainsKey(target)
                    && !SyncPathIgnoreRules.ShouldIgnore(target)
                    && !HeldSyncPaths.IsHeld(target, removed))
                {
                    result.RecordDeferredLocalPath(source.Value.RelativePath);
                }
            }
        }

        private static void DeferMovesWithUnavailableTargets(
            SyncRunResult result,
            IReadOnlyList<KeyValuePair<string, SyncStateEntry>> moveSources,
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath)
        {
            bool hasUnavailableTarget = localByPath.Any(local =>
                !stateByPath.ContainsKey(local.Key)
                && !remoteByPath.ContainsKey(local.Key)
                && result.IsLocalPathDeferred(local.Key));
            if (!hasUnavailableTarget)
            {
                return;
            }

            foreach (KeyValuePair<string, SyncStateEntry> source in moveSources)
            {
                if (stateByPath.ContainsKey(source.Key))
                {
                    result.RecordDeferredLocalPath(source.Value.RelativePath);
                }
            }
        }
    }
}
