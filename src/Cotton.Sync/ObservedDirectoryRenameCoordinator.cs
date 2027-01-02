// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal partial class ObservedDirectoryRenameCoordinator(
        IRemoteDirectorySynchronizer? remoteDirectories,
        ISyncStateStore stateStore,
        AppliedFolderMoves appliedFolderMoves,
        ILocalPlaceholderDirectoryIdReader? directoryIdentityReader,
        ILocalFileMetadataPathLookupScanner? localScanner,
        ILocalFolderContentsScanner? folderScanner,
        IRemotePathLookupCrawler? remoteScanner,
        SyncDirectoryReconciler directoryReconciler,
        ILogger logger)
    {
        public async Task CoalesceAsync(SyncRunContext context)
        {
            if (remoteDirectories is null)
            {
                return;
            }

            Dictionary<string, string> targets = new(LocalRenameTargetResolver.Resolve(
                context.DirectoryStateByPath, context.Options.Scope.LocalRenames, includeDescendants: true),
                StringComparer.OrdinalIgnoreCase);
            IReadOnlySet<string> inferred = await AddIdentityTargetsAsync(context, targets).ConfigureAwait(false);
            Dictionary<string, string> relocated = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string originalKey, string targetKey) in targets.OrderBy(item => GetPathDepth(item.Key)))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                string sourceKey = PathAfterParentMove(relocated, originalKey) ?? originalKey;
                if (!context.DirectoryStateByPath.TryGetValue(sourceKey, out SyncStateEntry? source)
                    || !context.LocalDirectoriesByPath.TryGetValue(targetKey, out LocalDirectorySnapshot? target)
                    || !context.RemoteDirectoriesByPath.TryGetValue(sourceKey, out RemoteDirectorySnapshot? remote)
                    || source.RemoteNodeId != remote.Node.Id)
                {
                    continue;
                }

                bool isCaseOnlyRename = string.Equals(sourceKey, targetKey, StringComparison.Ordinal)
                    && !string.Equals(source.RelativePath, target.RelativePath, StringComparison.Ordinal);
                bool localSourcePathMatchesState = context.LocalDirectoriesByPath.TryGetValue(
                        sourceKey,
                        out LocalDirectorySnapshot? localSource)
                    && string.Equals(localSource.RelativePath, source.RelativePath, StringComparison.Ordinal);
                if ((localSourcePathMatchesState
                        && !(inferred.Contains(originalKey) && IsReplaced(context, source)))
                    || (!isCaseOnlyRename
                        && (context.DirectoryStateByPath.ContainsKey(targetKey)
                            || context.RemoteDirectoriesByPath.ContainsKey(targetKey))))
                {
                    continue;
                }

                if (!isCaseOnlyRename
                    && await HasStoredEntriesAsync(context, target.RelativePath).ConfigureAwait(false))
                {
                    if (context.SyncPair.MaterializationMode == SyncPairMaterializationMode.WindowsVirtualFiles)
                    {
                        throw UnconfirmedMove(source, target.RelativePath);
                    }
                    continue;
                }

                if (inferred.Contains(originalKey)
                    && directoryIdentityReader!.ReadDirectoryId(context.SyncPair, target.RelativePath) != source.RemoteNodeId)
                {
                    throw new LocalFolderMovedException(target.RelativePath);
                }
                await EnsureDestinationParentAsync(context, target.RelativePath).ConfigureAwait(false);
                NodeDto renamed = await RelocateAsync(context, remoteDirectories, remote, target).ConfigureAwait(false);

                string sourcePath = source.RelativePath;
                string targetPath = target.RelativePath;
                await MoveStoredSubtreeAsync(context, sourcePath, targetPath).ConfigureAwait(false);
                appliedFolderMoves.Record(context.SyncPair.SyncPairId, sourcePath, targetPath);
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
                relocated.Add(originalKey, targetKey);
                await FollowEarlierChangesAsync(context, sourcePath, targetPath).ConfigureAwait(false);
                SyncActivityReporter.Record(context.Result, context.Options, SyncActivityKind.Moved,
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
                throw new LocalFolderMovedException(targetPath);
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
            List<(string SourcePath, SyncStateEntry Replacement)> replacements = [];
            await foreach (SyncStateEntry entry in stateStore.LoadEntriesByPathPrefixAsync(
                               context.SyncPair.SyncPairId, sourcePath, context.CancellationToken).ConfigureAwait(false))
            {
                string sourceEntryPath = entry.RelativePath;
                entry.RelativePath = ReplacePathPrefix(sourceEntryPath, sourcePath, targetPath);
                replacements.Add((sourceEntryPath, entry));
            }

            if (replacements.Count == 0)
            {
                return;
            }

            await SyncStateStorePathOperations.ReplaceEntriesAsync(
                    stateStore,
                    context.SyncPair.SyncPairId,
                    replacements.Select(static replacement => replacement.SourcePath).ToArray(),
                    replacements.Select(static replacement => replacement.Replacement).ToArray(),
                    context.CancellationToken)
                .ConfigureAwait(false);

            foreach ((string sourceEntryPath, SyncStateEntry movedEntry) in replacements)
            {
                string sourceKey = SyncPath.ToKey(sourceEntryPath);
                string targetKey = SyncPath.ToKey(movedEntry.RelativePath);
                switch (movedEntry.Kind)
                {
                    case SyncEntryKind.Directory:
                        context.DirectoryStateByPath.Remove(sourceKey);
                        context.DirectoryStateByPath[targetKey] = movedEntry;
                        break;
                    case SyncEntryKind.File:
                        context.FileStateByPath.Remove(sourceKey);
                        context.FileStateByPath[targetKey] = movedEntry;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(movedEntry), movedEntry.Kind, "Unknown sync state entry kind.");
                }
            }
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
