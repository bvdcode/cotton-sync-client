// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class ObservedDirectoryRenameCoordinator(
        IRemoteDirectorySynchronizer? remoteDirectories,
        ISyncStateStore stateStore)
    {
        public async Task CoalesceAsync(SyncRunContext context)
        {
            if (remoteDirectories is null || context.Options.Scope.LocalRenames.Count == 0)
            {
                return;
            }

            IReadOnlyDictionary<string, string> targets = LocalRenameTargetResolver.Resolve(
                context.DirectoryStateByPath, context.Options.Scope.LocalRenames);
            foreach ((string sourceKey, string targetKey) in targets)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (!context.DirectoryStateByPath.TryGetValue(sourceKey, out SyncStateEntry? source)
                    || context.LocalDirectoriesByPath.ContainsKey(sourceKey)
                    || !context.LocalDirectoriesByPath.TryGetValue(targetKey, out LocalDirectorySnapshot? target)
                    || context.DirectoryStateByPath.ContainsKey(targetKey)
                    || context.RemoteDirectoriesByPath.ContainsKey(targetKey)
                    || !context.RemoteDirectoriesByPath.TryGetValue(sourceKey, out RemoteDirectorySnapshot? remote)
                    || source.RemoteNodeId != remote.Node.Id
                    || !string.Equals(GetParentPath(source.RelativePath), GetParentPath(target.RelativePath),
                        StringComparison.OrdinalIgnoreCase)
                    || await HasStoredEntriesAsync(context, target.RelativePath).ConfigureAwait(false))
                {
                    continue;
                }

                NodeDto renamed = await remoteDirectories.RenameDirectoryAsync(
                    remote.Node.Id, GetFileName(target.RelativePath), context.CancellationToken).ConfigureAwait(false);
                if (renamed.Id != remote.Node.Id || renamed.ParentId != remote.Node.ParentId)
                {
                    throw new InvalidDataException("Remote folder rename changed its identity or parent.");
                }

                string sourcePath = source.RelativePath;
                string targetPath = target.RelativePath;
                await MoveStoredSubtreeAsync(context, sourcePath, targetPath).ConfigureAwait(false);
                MoveRemoteSubtree(context.RemoteDirectoriesByPath, sourceKey, sourcePath, targetPath,
                    (entry, path) => new RemoteDirectorySnapshot
                    {
                        RelativePath = path,
                        Node = entry.Node.Id == renamed.Id ? renamed : entry.Node,
                    }, entry => entry.RelativePath);
                MoveRemoteSubtree(context.RemoteFilesByPath, sourceKey, sourcePath, targetPath,
                    (entry, path) => new RemoteFileSnapshot { RelativePath = path, File = entry.File },
                    entry => entry.RelativePath);
                SyncActivityReporter.Record(context.Result, context.Options, SyncActivityKind.Converged,
                    target.RelativePath, "Renamed remote folder while preserving its identity.");
            }
        }

        private async Task MoveStoredSubtreeAsync(SyncRunContext context, string sourcePath, string targetPath)
        {
            List<SyncStateEntry> moved = [];
            await foreach (SyncStateEntry entry in stateStore.LoadEntriesByPathPrefixAsync(
                               context.SyncPair.SyncPairId, sourcePath, context.CancellationToken).ConfigureAwait(false))
            {
                string sourceKey = SyncPath.ToKey(entry.RelativePath);
                entry.RelativePath = ReplacePathPrefix(entry.RelativePath, sourcePath, targetPath);
                string targetKey = SyncPath.ToKey(entry.RelativePath);
                switch (entry.Kind)
                {
                    case SyncEntryKind.Directory:
                        context.DirectoryStateByPath.Remove(sourceKey);
                        context.DirectoryStateByPath[targetKey] = entry;
                        break;
                    case SyncEntryKind.File:
                        context.FileStateByPath.Remove(sourceKey);
                        context.FileStateByPath[targetKey] = entry;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(entry), entry.Kind, "Unknown sync state entry kind.");
                }
                moved.Add(entry);
            }

            await stateStore.UpsertManyAsync(moved, context.CancellationToken).ConfigureAwait(false);
            await stateStore.DeleteByPathPrefixAsync(context.SyncPair.SyncPairId, sourcePath, context.CancellationToken)
                .ConfigureAwait(false);
        }

        private static void MoveRemoteSubtree<T>(Dictionary<string, T> entries, string sourceKey,
            string sourcePath, string targetPath, Func<T, string, T> rebase, Func<T, string> pathSelector)
        {
            foreach ((string key, T entry) in entries
                         .Where(item => IsSameOrDescendantPathKey(item.Key, sourceKey)).ToArray())
            {
                entries.Remove(key);
                string path = ReplacePathPrefix(pathSelector(entry), sourcePath, targetPath);
                entries[SyncPath.ToKey(path)] = rebase(entry, path);
            }
        }

        private async Task<bool> HasStoredEntriesAsync(SyncRunContext context, string path)
        {
            await foreach (SyncStateEntry _ in stateStore.LoadEntriesByPathPrefixAsync(
                               context.SyncPair.SyncPairId, path, context.CancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            return false;
        }
    }
}
