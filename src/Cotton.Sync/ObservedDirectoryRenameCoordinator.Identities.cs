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

            await LoadScopedChildDirectoriesAsync(context).ConfigureAwait(false);
            Dictionary<Guid, string> candidates = FindDisplacedDirectories(context, directoryIdentityReader);
            if (candidates.Count == 0)
            {
                return inferred;
            }

            List<SyncStateEntry> sources = await LoadSourcesAsync(context, candidates).ConfigureAwait(false);
            if (await ScanUnknownDirectoriesAsync(context, candidates, sources).ConfigureAwait(false))
            {
                candidates = FindDisplacedDirectories(context, directoryIdentityReader);
                sources = await LoadSourcesAsync(context, candidates).ConfigureAwait(false);
            }
            if (!context.Options.Scope.IsFull && await ExpandInferredTargetsAsync(
                    context, candidates, sources, directoryIdentityReader).ConfigureAwait(false))
            {
                sources = await LoadSourcesAsync(context, candidates).ConfigureAwait(false);
            }

            await ResolveTrackedMovesAsync(context, candidates, sources, targets).ConfigureAwait(false);
            RemoveStaleTargets(candidates, sources, targets);
            HashSet<Guid> seen = [];
            Dictionary<string, string> verified = new(StringComparer.OrdinalIgnoreCase);
            foreach (SyncStateEntry source in sources.OrderBy(entry => GetPathDepth(entry.RelativePath)))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                Guid id = source.RemoteNodeId!.Value;
                string sourceKey = SyncPath.ToKey(source.RelativePath);
                string key = candidates[id];
                string path = context.LocalDirectoriesByPath[key].RelativePath;
                if (!seen.Add(id) || IsOccupied(context, source, sourceKey, key))
                {
                    throw UnconfirmedMove(source, path);
                }

                string? afterParentMove = PathAfterParentMove(verified, sourceKey);
                if (afterParentMove is null && !context.Options.Scope.IsFull && !context.DirectoryStateByPath.ContainsKey(sourceKey))
                {
                    await LoadMoveSourceAsync(context, source, sourceKey, path).ConfigureAwait(false);
                }

                if (!context.RemoteDirectoriesByPath.TryGetValue(sourceKey, out RemoteDirectorySnapshot? remote)
                    || remote.Node.Id != id)
                {
                    throw UnconfirmedMove(source, path);
                }
                verified.Add(sourceKey, key);
                if (!string.Equals(afterParentMove, key, StringComparison.OrdinalIgnoreCase))
                {
                    targets[sourceKey] = key;
                    inferred.Add(sourceKey);
                }
            }
            return inferred;
        }

        // A repeated pass can carry renames that were already applied, so the folder identity decides.
        private static void RemoveStaleTargets(Dictionary<Guid, string> candidates, List<SyncStateEntry> sources,
            IDictionary<string, string> targets)
        {
            Dictionary<string, string> sourceByTarget = new(StringComparer.OrdinalIgnoreCase);
            foreach (SyncStateEntry source in sources)
            {
                sourceByTarget[candidates[source.RemoteNodeId!.Value]] = SyncPath.ToKey(source.RelativePath);
            }
            Dictionary<string, string> targetBySource = sourceByTarget.ToDictionary(
                static item => item.Value, static item => item.Key, StringComparer.OrdinalIgnoreCase);

            foreach ((string source, string target) in targets.ToArray())
            {
                if (!string.Equals(targetBySource.GetValueOrDefault(source, target), target, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(sourceByTarget.GetValueOrDefault(target, source), source, StringComparison.OrdinalIgnoreCase))
                {
                    targets.Remove(source);
                }
            }
        }

        private async Task LoadScopedChildDirectoriesAsync(SyncRunContext context)
        {
            if (context.Options.Scope.IsFull || localScanner is null)
            {
                return;
            }

            HashSet<string> requested = context.Options.Scope.LocalChangedPaths.Select(SyncPath.ToKey)
                .Where(context.LocalDirectoriesByPath.ContainsKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (requested.Count == 0)
            {
                return;
            }

            string[] paths = context.RemoteDirectoriesByPath
                .Where(item => context.DirectoryStateByPath.ContainsKey(item.Key)
                    && !context.LocalDirectoriesByPath.ContainsKey(item.Key)
                    && HasScannedAncestor(item.Key, requested))
                .Select(item => item.Value.RelativePath).ToArray();
            if (paths.Length == 0)
            {
                return;
            }
            LocalTreeLookupSnapshot children = await localScanner.ScanPathMetadataLookupsAsync(
                context.SyncPair.LocalRootPath, paths, progress: null,
                includeDirectoryDescendants: false, context.CancellationToken).ConfigureAwait(false);
            foreach (string path in paths)
            {
                string key = SyncPath.ToKey(path);
                if (children.DirectoriesByPath.TryGetValue(key, out LocalDirectorySnapshot? child))
                {
                    context.LocalDirectoriesByPath.TryAdd(key, child);
                }
            }
        }

        private async Task<bool> ExpandInferredTargetsAsync(SyncRunContext context,
            Dictionary<Guid, string> candidates, List<SyncStateEntry> sources, ILocalPlaceholderDirectoryIdReader reader)
        {
            HashSet<string> scanned = context.Options.Scope.LocalRenames
                .Select(rename => SyncPath.ToKey(rename.TargetPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int initialCount = context.LocalDirectoriesByPath.Count;
            HashSet<string> requested = context.Options.Scope.LocalChangedPaths.Select(SyncPath.ToKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (SyncStateEntry source in sources.OrderBy(entry => GetPathDepth(candidates[entry.RemoteNodeId!.Value])))
            {
                string target = candidates[source.RemoteNodeId!.Value];
                if (context.DirectoryStateByPath.ContainsKey(target))
                {
                    string root = GetConflictingBranches(source.RelativePath, target).Target;
                    if (requested.Contains(root) && context.LocalDirectoriesByPath.ContainsKey(root))
                    {
                        target = root;
                    }
                }
                if (!HasScannedAncestor(target, scanned))
                {
                    await ExpandTargetAsync(context, context.LocalDirectoriesByPath[target].RelativePath).ConfigureAwait(false);
                    scanned.Add(target);
                }
            }
            if (context.LocalDirectoriesByPath.Count == initialCount)
            {
                return false;
            }

            Dictionary<Guid, string> expanded = FindDisplacedDirectories(context, reader);
            foreach (SyncStateEntry source in sources)
            {
                Guid id = source.RemoteNodeId!.Value;
                if (expanded.GetValueOrDefault(id) != candidates[id])
                {
                    throw UnconfirmedMove(source, context.LocalDirectoriesByPath[candidates[id]].RelativePath);
                }
            }
            foreach ((Guid id, string target) in expanded)
            {
                candidates[id] = target;
            }
            return true;
        }

        private static bool HasScannedAncestor(string path, HashSet<string> scanned)
        {
            for (string key = path; key.Length > 0; key = GetParentPath(key))
            {
                if (scanned.Contains(key))
                {
                    return true;
                }
            }
            return false;
        }

        private bool IsReplaced(SyncRunContext context, SyncStateEntry source)
        {
            return directoryIdentityReader!.ReadDirectoryId(context.SyncPair, source.RelativePath) != source.RemoteNodeId;
        }

        private bool IsOccupied(SyncRunContext context, SyncStateEntry source, string sourceKey, string key)
        {
            return (context.LocalDirectoriesByPath.ContainsKey(sourceKey) && !IsReplaced(context, source))
                || context.LocalFilesByPath.ContainsKey(sourceKey)
                || context.DirectoryStateByPath.ContainsKey(key) || context.FileStateByPath.ContainsKey(key)
                || context.RemoteDirectoriesByPath.ContainsKey(key) || context.RemoteFilesByPath.ContainsKey(key);
        }

        private static string? PathAfterParentMove(Dictionary<string, string> moves, string sourceKey)
        {
            for (string parent = GetParentPath(sourceKey); parent.Length > 0; parent = GetParentPath(parent))
            {
                if (moves.TryGetValue(parent, out string? target))
                {
                    return ReplacePathPrefix(sourceKey, parent, target);
                }
            }
            return null;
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
            if ((local.DirectoriesByPath.ContainsKey(sourceKey) && !IsReplaced(context, source))
                || local.FilesByPath.ContainsKey(sourceKey)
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
