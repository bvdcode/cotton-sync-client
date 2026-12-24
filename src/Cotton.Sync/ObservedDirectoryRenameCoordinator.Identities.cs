// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal partial class ObservedDirectoryRenameCoordinator
    {
        private async Task<IReadOnlySet<string>> AddIdentityTargetsAsync(SyncRunContext context, IDictionary<string, string> targets)
        {
            HashSet<string> inferred = new(StringComparer.OrdinalIgnoreCase);
            if (directoryIdentityReader is null
                || context.SyncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles)
            {
                return inferred;
            }

            Dictionary<Guid, string> candidates = FindDisplacedDirectories(context, directoryIdentityReader);
            if (candidates.Count == 0)
            {
                return inferred;
            }

            List<SyncStateEntry> sources = await LoadSourcesAsync(context, candidates).ConfigureAwait(false);
            HashSet<Guid> seen = [];
            Dictionary<string, string> verified = new(StringComparer.OrdinalIgnoreCase);
            foreach (SyncStateEntry source in sources.OrderBy(entry => GetPathDepth(entry.RelativePath)))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                Guid id = source.RemoteNodeId!.Value;
                string sourceKey = SyncPath.ToKey(source.RelativePath);
                string key = candidates[id];
                string path = context.LocalDirectoriesByPath[key].RelativePath;
                if (!seen.Add(id) || IsOccupied(context, sourceKey, key)
                    || (targets.TryGetValue(sourceKey, out string? existing)
                        && !string.Equals(existing, key, StringComparison.OrdinalIgnoreCase)))
                {
                    throw UnconfirmedMove(source, path);
                }

                bool covered = IsCoveredByParent(verified, sourceKey, key);
                if (!covered && !context.Options.Scope.IsFull && !context.DirectoryStateByPath.ContainsKey(sourceKey))
                {
                    await LoadMoveSourceAsync(context, source, sourceKey, path).ConfigureAwait(false);
                }

                if (!context.RemoteDirectoriesByPath.TryGetValue(sourceKey, out RemoteDirectorySnapshot? remote)
                    || remote.Node.Id != id)
                {
                    throw UnconfirmedMove(source, path);
                }
                verified.Add(sourceKey, key);
                if (!covered)
                {
                    targets[sourceKey] = key;
                    inferred.Add(sourceKey);
                }
            }
            return inferred;
        }

        private static bool IsOccupied(SyncRunContext context, string sourceKey, string key)
        {
            return context.LocalDirectoriesByPath.ContainsKey(sourceKey) || context.LocalFilesByPath.ContainsKey(sourceKey)
                || context.DirectoryStateByPath.ContainsKey(key) || context.FileStateByPath.ContainsKey(key)
                || context.RemoteDirectoriesByPath.ContainsKey(key) || context.RemoteFilesByPath.ContainsKey(key);
        }

        private static bool IsCoveredByParent(Dictionary<string, string> verified, string sourceKey, string targetKey)
        {
            for (string parent = GetParentPath(sourceKey); parent.Length > 0; parent = GetParentPath(parent))
            {
                if (verified.TryGetValue(parent, out string? target))
                {
                    return string.Equals(ReplacePathPrefix(sourceKey, parent, target), targetKey, StringComparison.OrdinalIgnoreCase);
                }
            }
            return false;
        }

        private async Task<List<SyncStateEntry>> LoadSourcesAsync(SyncRunContext context, Dictionary<Guid, string> candidates)
        {
            if (context.Options.Scope.IsFull)
            {
                return context.DirectoryStateByPath.Values.Where(entry =>
                    entry.RemoteNodeId is Guid id && candidates.ContainsKey(id)).ToList();
            }
            List<SyncStateEntry> sources = [];
            await foreach (SyncStateEntry entry in stateStore.LoadEntriesByRemoteIdsAsync(
                context.SyncPair.SyncPairId, candidates.Keys, [], context.CancellationToken).ConfigureAwait(false))
            {
                sources.Add(entry);
            }
            return sources;
        }

        private static Dictionary<Guid, string> FindDisplacedDirectories(
            SyncRunContext context, ILocalPlaceholderDirectoryIdReader reader)
        {
            Dictionary<Guid, string> candidates = [];
            foreach ((string key, LocalDirectorySnapshot folder) in context.LocalDirectoriesByPath)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                Guid? id = reader.ReadDirectoryId(context.SyncPair, folder.RelativePath);
                if (id is null || id == Guid.Empty || context.DirectoryStateByPath.GetValueOrDefault(key)?.RemoteNodeId == id
                    || context.RemoteDirectoriesByPath.GetValueOrDefault(key)?.Node.Id == id)
                {
                    continue;
                }

                if (!candidates.TryAdd(id.Value, key))
                {
                    throw new InvalidDataException(VirtualFileUserFacingCopy.CreateFolderLocationUnconfirmedMessage(folder.RelativePath));
                }
            }
            return candidates;
        }

        private async Task LoadMoveSourceAsync(SyncRunContext context, SyncStateEntry source, string sourceKey, string path)
        {
            if (localScanner is null || remoteScanner is null)
            {
                throw UnconfirmedMove(source, path);
            }

            LocalTreeLookupSnapshot local = await localScanner.ScanPathMetadataLookupsAsync(
                context.SyncPair.LocalRootPath, [source.RelativePath], progress: null,
                includeDirectoryDescendants: false, context.CancellationToken).ConfigureAwait(false);
            string parent = GetParentPath(source.RelativePath);
            if (local.DirectoriesByPath.ContainsKey(sourceKey) || local.FilesByPath.ContainsKey(sourceKey)
                || (parent.Length > 0 && !local.DirectoriesByPath.ContainsKey(SyncPath.ToKey(parent))))
            {
                throw UnconfirmedMove(source, path);
            }

            RemoteTreeLookupSnapshot cloud = await remoteScanner.CrawlPathLookupsAsync(
                context.SyncPair.RemoteRootNodeId, [source.RelativePath], progress: null, context.CancellationToken)
                .ConfigureAwait(false);
            foreach ((string key, RemoteDirectorySnapshot folder) in cloud.DirectoriesByPath)
            {
                if (IsSameOrDescendantPathKey(key, sourceKey))
                {
                    context.RemoteDirectoriesByPath[key] = folder;
                }
            }
            foreach ((string key, RemoteFileSnapshot file) in cloud.FilesByPath)
            {
                if (IsSameOrDescendantPathKey(key, sourceKey))
                {
                    context.RemoteFilesByPath[key] = file;
                }
            }
            context.DirectoryStateByPath[sourceKey] = source;
        }

        private InvalidDataException UnconfirmedMove(SyncStateEntry source, string targetPath)
        {
            logger.LogWarning("Could not confirm folder move from {SourcePath} to {TargetPath} for node {NodeId}.",
                source.RelativePath, targetPath, source.RemoteNodeId);
            return new InvalidDataException(VirtualFileUserFacingCopy.CreateFolderLocationUnconfirmedMessage(targetPath));
        }
    }
}
