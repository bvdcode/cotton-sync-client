// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class ObservedDirectoryRenameCoordinator(
        IRemoteDirectorySynchronizer? remoteDirectories,
        ISyncStateStore stateStore,
        ILocalPlaceholderDirectoryIdReader? directoryIdentityReader,
        ILocalFileMetadataPathLookupScanner? localScanner,
        SyncDirectoryReconciler directoryReconciler)
    {
        public async Task CoalesceAsync(SyncRunContext context)
        {
            if (remoteDirectories is null)
            {
                return;
            }

            Dictionary<string, string> targets = new(LocalRenameTargetResolver.Resolve(
                context.DirectoryStateByPath, context.Options.Scope.LocalRenames), StringComparer.OrdinalIgnoreCase);
            AddIdentityTargets(context, targets);
            foreach ((string sourceKey, string targetKey) in targets.OrderBy(item => GetPathDepth(item.Key)))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (!context.DirectoryStateByPath.TryGetValue(sourceKey, out SyncStateEntry? source)
                    || context.LocalDirectoriesByPath.ContainsKey(sourceKey)
                    || !context.LocalDirectoriesByPath.TryGetValue(targetKey, out LocalDirectorySnapshot? target)
                    || context.DirectoryStateByPath.ContainsKey(targetKey)
                    || context.RemoteDirectoriesByPath.ContainsKey(targetKey)
                    || !context.RemoteDirectoriesByPath.TryGetValue(sourceKey, out RemoteDirectorySnapshot? remote)
                    || source.RemoteNodeId != remote.Node.Id
                    || await HasStoredEntriesAsync(context, target.RelativePath).ConfigureAwait(false))
                {
                    continue;
                }

                await ExpandTargetAsync(context, target.RelativePath).ConfigureAwait(false);
                await EnsureDestinationParentAsync(context, target.RelativePath).ConfigureAwait(false);
                NodeDto renamed = await RelocateAsync(context, remoteDirectories, remote, target).ConfigureAwait(false);

                string sourcePath = source.RelativePath;
                string targetPath = target.RelativePath;
                await MoveStoredSubtreeAsync(context, sourcePath, targetPath).ConfigureAwait(false);
                MoveRemoteSubtree(context.RemoteDirectoriesByPath, sourceKey, sourcePath, targetPath,
                    (entry, path) => new RemoteDirectorySnapshot
                    {
                        RelativePath = path,
                        Node = entry.Node.Id == renamed.Id ? renamed : entry.Node,
                        HasCompleteChildListing = entry.HasCompleteChildListing,
                    }, entry => entry.RelativePath);
                MoveRemoteSubtree(context.RemoteFilesByPath, sourceKey, sourcePath, targetPath,
                    (entry, path) => new RemoteFileSnapshot { RelativePath = path, File = entry.File },
                    entry => entry.RelativePath);
                SyncActivityReporter.Record(context.Result, context.Options, SyncActivityKind.Converged,
                    target.RelativePath, "Moved remote folder while preserving its identity.");
            }
        }

        private async Task EnsureDestinationParentAsync(SyncRunContext context, string targetPath)
        {
            List<string> missingParents = [];
            for (string path = GetParentPath(targetPath); path.Length > 0; path = GetParentPath(path))
            {
                string key = SyncPath.ToKey(path);
                if (context.RemoteDirectoriesByPath.ContainsKey(key))
                {
                    break;
                }
                if (!context.LocalDirectoriesByPath.ContainsKey(key) || context.DirectoryStateByPath.ContainsKey(key))
                {
                    throw new InvalidDataException("The destination parent could not be confirmed in Cotton Cloud.");
                }
                missingParents.Add(key);
            }
            if (missingParents.Count == 0)
            {
                return;
            }
            missingParents.Reverse();
            await directoryReconciler.ReconcileWithoutBaselineAsync(new DirectoryReconciliationContext(
                context.SyncPair, context.Options, context.Result, missingParents,
                context.LocalDirectoriesByPath, context.RemoteDirectoriesByPath, context.DirectoryStateByPath,
                context.TreeLookups.RemoteRootNode, context.StartedAtUtc, context.CancellationToken)).ConfigureAwait(false);
        }

        private async Task ExpandTargetAsync(SyncRunContext context, string targetPath)
        {
            if (context.Options.Scope.IsFull || localScanner is null
                || context.SyncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles)
            {
                return;
            }

            LocalTreeLookupSnapshot snapshot = await localScanner.ScanPathMetadataLookupsAsync(
                context.SyncPair.LocalRootPath, [targetPath], progress: null,
                includeDirectoryDescendants: true, context.CancellationToken).ConfigureAwait(false);
            if (!snapshot.DirectoriesByPath.ContainsKey(SyncPath.ToKey(targetPath)))
            {
                throw new IOException("The local destination folder disappeared before the cloud move.");
            }
            foreach ((string key, LocalDirectorySnapshot directory) in snapshot.DirectoriesByPath)
            {
                context.LocalDirectoriesByPath[key] = directory;
            }
            foreach ((string key, LocalFileSnapshot file) in snapshot.FilesByPath)
            {
                context.LocalFilesByPath[key] = file;
            }
        }

        private void AddIdentityTargets(SyncRunContext context, IDictionary<string, string> targets)
        {
            if (directoryIdentityReader is null
                || context.SyncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles)
            {
                return;
            }

            Dictionary<Guid, string> sources = context.DirectoryStateByPath
                .Where(entry => entry.Value.RemoteNodeId.HasValue
                    && !context.LocalDirectoriesByPath.ContainsKey(entry.Key)
                    && context.RemoteDirectoriesByPath.TryGetValue(entry.Key, out RemoteDirectorySnapshot? remote)
                    && remote.Node.Id == entry.Value.RemoteNodeId)
                .GroupBy(entry => entry.Value.RemoteNodeId!.Value)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single().Key);
            if (sources.Count == 0)
            {
                return;
            }

            HashSet<string> changedKeys = context.Options.Scope.LocalChangedPaths.Select(SyncPath.ToKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach ((string key, LocalDirectorySnapshot folder) in context.LocalDirectoriesByPath)
            {
                if (context.DirectoryStateByPath.ContainsKey(key) && !changedKeys.Contains(key))
                {
                    continue;
                }

                Guid? id = directoryIdentityReader.ReadDirectoryId(context.SyncPair, folder.RelativePath);
                if (id.HasValue && sources.TryGetValue(id.Value, out string? sourceKey))
                {
                    if (context.DirectoryStateByPath.ContainsKey(key) || context.RemoteDirectoriesByPath.ContainsKey(key))
                    {
                        throw new InvalidDataException("The moved local folder conflicts with an existing cloud folder. Both cloud folders were kept.");
                    }
                    if (targets.TryGetValue(sourceKey, out string? existing)
                        && !string.Equals(existing, key, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Multiple local folders claim the same cloud directory identity.");
                    }
                    targets[sourceKey] = key;
                }
            }
        }

        private static async Task<NodeDto> RelocateAsync(SyncRunContext context,
            IRemoteDirectorySynchronizer synchronizer, RemoteDirectorySnapshot remote, LocalDirectorySnapshot target)
        {
            string parentPath = GetParentPath(target.RelativePath);
            Guid parentId = context.TreeLookups.RemoteRootNode.Id;
            if (parentPath.Length > 0)
            {
                if (!context.RemoteDirectoriesByPath.TryGetValue(SyncPath.ToKey(parentPath), out RemoteDirectorySnapshot? parent))
                {
                    throw new InvalidDataException("The destination cloud folder was not resolved.");
                }
                parentId = parent.Node.Id;
            }
            string name = GetFileName(target.RelativePath);
            NodeDto node = remote.Node;
            if (node.ParentId != parentId)
            {
                node = await synchronizer.MoveDirectoryAsync(node.Id, parentId, context.CancellationToken).ConfigureAwait(false);
                if (node.Id != remote.Node.Id || node.ParentId != parentId)
                {
                    throw new InvalidDataException("Remote folder move returned an unexpected identity or parent.");
                }
            }
            if (!string.Equals(node.Name, name, StringComparison.Ordinal))
            {
                node = await synchronizer.RenameDirectoryAsync(node.Id, name, context.CancellationToken).ConfigureAwait(false);
            }
            if (node.Id != remote.Node.Id || node.ParentId != parentId || node.Name != name)
            {
                throw new InvalidDataException("Remote folder relocation returned an unexpected identity or location.");
            }
            return node;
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
