// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    /// <summary>
    /// Turns locally missing items into new cloud items so that every later pass restores them.
    /// </summary>
    internal class MissingLocalItemRestorer(
        ISyncStateStore stateStore,
        SyncDirectoryReconciler directoryReconciler)
    {
        public async Task RestoreAsync(SyncRunContext context)
        {
            string[] directoryKeys = FindMissingKeys(
                context,
                context.DirectoryStateByPath,
                context.LocalDirectoriesByPath,
                context.RemoteDirectoriesByPath);
            string[] fileKeys = FindMissingKeys(
                context,
                context.FileStateByPath,
                context.LocalFilesByPath,
                context.RemoteFilesByPath);
            if (directoryKeys.Length == 0 && fileKeys.Length == 0)
            {
                return;
            }

            await stateStore.ReplacePathsAsync(
                    context.SyncPair.SyncPairId,
                    [.. directoryKeys, .. fileKeys],
                    [],
                    context.CancellationToken)
                .ConfigureAwait(false);
            foreach (string key in directoryKeys)
            {
                context.DirectoryStateByPath.Remove(key);
            }

            foreach (string key in fileKeys)
            {
                context.FileStateByPath.Remove(key);
            }

            await directoryReconciler.ReconcileWithoutBaselineAsync(new DirectoryReconciliationContext(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    directoryKeys,
                    context.LocalDirectoriesByPath,
                    context.RemoteDirectoriesByPath,
                    context.DirectoryStateByPath,
                    context.TreeLookups.RemoteRootNode,
                    context.StartedAtUtc,
                    context.CancellationToken))
                .ConfigureAwait(false);
        }

        private static string[] FindMissingKeys<TLocal, TRemote>(
            SyncRunContext context,
            Dictionary<string, SyncStateEntry> stateByPath,
            Dictionary<string, TLocal> localByPath,
            Dictionary<string, TRemote> remoteByPath)
        {
            IReadOnlySet<string> changedKeys = BuildExactScopedPathKeys(context.Options.Scope.LocalChangedPaths);
            IReadOnlySet<string> deletedKeys = BuildExactScopedPathKeys(context.Options.Scope.LocalDeletedPaths);
            return stateByPath
                .Where(state => !localByPath.ContainsKey(state.Key)
                    && remoteByPath.ContainsKey(state.Key)
                    && !context.Result.IsLocalPathDeferred(state.Value.RelativePath)
                    && ShouldRestore(context.Options, state.Key, changedKeys, deletedKeys))
                .Select(static state => state.Key)
                .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static bool ShouldRestore(
            SyncRunOptions options,
            string key,
            IReadOnlySet<string> changedKeys,
            IReadOnlySet<string> deletedKeys)
        {
            if (!options.RestoreMissingLocalFiles)
            {
                return options.Scope.IsFull && !IsInsideDeletedPath(key, deletedKeys);
            }

            return options.Scope.IsFull || changedKeys.Contains(key) || IsInsideDeletedPath(key, deletedKeys);
        }

        private static bool IsInsideDeletedPath(string key, IReadOnlySet<string> deletedKeys)
        {
            for (string path = key; !string.IsNullOrEmpty(path); path = GetParentPath(path))
            {
                if (deletedKeys.Contains(path))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
