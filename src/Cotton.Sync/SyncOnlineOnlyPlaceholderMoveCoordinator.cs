// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using static Cotton.Sync.RemoteSyncErrorClassifier;
using static Cotton.Sync.SyncBaselineFactory;
using static Cotton.Sync.SyncFileStateEvaluator;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class SyncOnlineOnlyPlaceholderMoveCoordinator(
        ILocalPlaceholderFileIdReader? fileIdReader,
        SyncFileMaterializer fileMaterializer,
        ISyncStateStore stateStore,
        IRemoteFileSynchronizer remoteFiles,
        SyncRemoteFileTransfer fileTransfer)
    {
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        public async Task CoalesceAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath,
            CancellationToken cancellationToken)
        {
            if (syncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles)
            {
                return;
            }

            OnlineOnlyPlaceholderMoveContext context = new OnlineOnlyPlaceholderMoveContext(
                syncPair,
                options,
                result,
                localByPath,
                remoteByPath,
                stateByPath,
                cancellationToken);
            IReadOnlySet<string> scopedKeys = BuildExactScopedPathKeys(options.Scope.LocalChangedPaths);
            IReadOnlySet<string> deletedKeys = BuildExactScopedPathKeys(options.Scope.LocalDeletedPaths);
            IReadOnlyList<OnlineOnlyPlaceholderMoveSource> sources = FindOnlineOnlyPlaceholderMoveSources(
                context,
                fileIdReader is null ? deletedKeys : null);
            IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> targets = FindOnlineOnlyPlaceholderMoveTargets(context);
            if (targets.Count == 0)
            {
                return;
            }

            IReadOnlyDictionary<string, Guid?> targetIds = ReadTargetIds(context, targets);
            IReadOnlyList<OnlineOnlyPlaceholderMoveMatch> matches = fileIdReader is null
                ? FindUnambiguousOnlineOnlyPlaceholderMoveMatches(options, scopedKeys, sources, targets)
                : FindIdentifiedMoves(context, targetIds, deletedKeys, sources, targets);
            foreach (OnlineOnlyPlaceholderMoveMatch match in matches)
            {
                await ApplyOnlineOnlyPlaceholderMoveAsync(context, match).ConfigureAwait(false);
            }

            HashSet<string> movedKeys = matches.Select(match => match.TargetKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            RecordDeferredDeletedPlaceholders(
                context,
                targetIds,
                deletedKeys,
                targets.Where(target => !movedKeys.Contains(target.TargetKey)).ToArray());
        }

        private IReadOnlyDictionary<string, Guid?> ReadTargetIds(
            OnlineOnlyPlaceholderMoveContext context,
            IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> targets)
        {
            Dictionary<string, Guid?> targetIds = new(PathComparer);
            if (fileIdReader is null)
            {
                return targetIds;
            }

            foreach (OnlineOnlyPlaceholderMoveTarget target in targets)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                targetIds[target.TargetKey] = fileIdReader.ReadFileId(context.SyncPair, target.Local.RelativePath);
            }

            return targetIds;
        }

        private static void RecordDeferredDeletedPlaceholders(
            OnlineOnlyPlaceholderMoveContext context,
            IReadOnlyDictionary<string, Guid?> targetIds,
            IReadOnlySet<string> deletedKeys,
            IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> targets)
        {
            if (targetIds.Count == 0 || targets.Count == 0)
            {
                return;
            }

            HashSet<long> unidentifiedSizes = targets
                .Where(target => !targetIds[target.TargetKey].HasValue)
                .Select(target => target.Local.SizeBytes)
                .ToHashSet();
            foreach (KeyValuePair<string, SyncStateEntry> state in context.StateByPath)
            {
                if (!deletedKeys.Contains(state.Key)
                    || !IsOnlineOnlyPlaceholderState(state.Value)
                    || state.Value.PlaceholderIdentity is not { Length: > 0 }
                    || !context.RemoteByPath.TryGetValue(state.Key, out RemoteFileSnapshot? remote)
                    || !RemoteMatchesBaseline(remote.File, state.Value))
                {
                    continue;
                }

                bool hasSingleForeignTarget = targets is [{ } target]
                    && targetIds[target.TargetKey] is { } foreignId
                    && foreignId != remote.File.Id
                    && VirtualFilesPlaceholderAdoptionPolicy.CanAdopt(target.Local, remote.File);
                if (hasSingleForeignTarget || unidentifiedSizes.Contains(remote.File.SizeBytes))
                {
                    context.Result.RecordDeferredLocalPath(state.Value.RelativePath);
                }
            }
        }

        private static IReadOnlyList<OnlineOnlyPlaceholderMoveMatch> FindIdentifiedMoves(
            OnlineOnlyPlaceholderMoveContext context,
            IReadOnlyDictionary<string, Guid?> targetIds,
            IReadOnlySet<string> deletedKeys,
            IReadOnlyList<OnlineOnlyPlaceholderMoveSource> sources,
            IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> targets)
        {
            Dictionary<Guid, OnlineOnlyPlaceholderMoveTarget?> destinations = IndexMoveTargets(targetIds, targets);
            List<OnlineOnlyPlaceholderMoveMatch> matches = [];
            foreach (IGrouping<Guid, OnlineOnlyPlaceholderMoveSource> group in sources.GroupBy(source => source.Remote.File.Id))
            {
                OnlineOnlyPlaceholderMoveSource source = group.First();
                if (!destinations.TryGetValue(group.Key, out OnlineOnlyPlaceholderMoveTarget? candidate))
                {
                    foreach (OnlineOnlyPlaceholderMoveSource unresolved in group.Where(item => !deletedKeys.Contains(item.SourceKey)))
                    {
                        context.Result.RecordDeferredLocalPath(unresolved.State.RelativePath);
                    }

                    continue;
                }

                if (candidate is not { } target || group.Count() != 1
                    || source.State.RemoteFileId != group.Key)
                {
                    foreach (OnlineOnlyPlaceholderMoveSource unresolved in group)
                    {
                        context.Result.RecordDeferredLocalPath(unresolved.State.RelativePath);
                    }

                    continue;
                }

                matches.Add(new OnlineOnlyPlaceholderMoveMatch(
                    source.SourceKey, source.State, source.Remote, target.TargetKey, target.Local));
            }

            return matches;
        }

        private static Dictionary<Guid, OnlineOnlyPlaceholderMoveTarget?> IndexMoveTargets(
            IReadOnlyDictionary<string, Guid?> targetIds,
            IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> targets)
        {
            Dictionary<Guid, OnlineOnlyPlaceholderMoveTarget?> destinations = [];
            foreach (OnlineOnlyPlaceholderMoveTarget target in targets)
            {
                Guid? id = targetIds[target.TargetKey];
                if (id.HasValue && !destinations.TryAdd(id.Value, target))
                {
                    destinations[id.Value] = null;
                }
            }

            return destinations;
        }

        private static IReadOnlyList<OnlineOnlyPlaceholderMoveSource> FindOnlineOnlyPlaceholderMoveSources(
            OnlineOnlyPlaceholderMoveContext context,
            IReadOnlySet<string>? excludedKeys)
        {
            List<OnlineOnlyPlaceholderMoveSource> sources = [];
            foreach (KeyValuePair<string, SyncStateEntry> state in context.StateByPath)
            {
                bool isCaseOnlyRename = context.LocalByPath.TryGetValue(state.Key, out LocalFileSnapshot? local)
                    && !string.Equals(local.RelativePath, state.Value.RelativePath, StringComparison.Ordinal);
                if (!IsOnlineOnlyPlaceholderState(state.Value)
                    || state.Value.PlaceholderIdentity is not { Length: > 0 }
                    || excludedKeys?.Contains(state.Key) == true
                    || (!isCaseOnlyRename && context.LocalByPath.ContainsKey(state.Key))
                    || !context.RemoteByPath.TryGetValue(state.Key, out RemoteFileSnapshot? remote)
                    || !RemoteMatchesBaseline(remote.File, state.Value))
                {
                    continue;
                }

                sources.Add(new OnlineOnlyPlaceholderMoveSource(state.Key, state.Value, remote));
            }

            return sources;
        }

        private static IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> FindOnlineOnlyPlaceholderMoveTargets(
            OnlineOnlyPlaceholderMoveContext context)
        {
            List<OnlineOnlyPlaceholderMoveTarget> targets = [];
            foreach (KeyValuePair<string, LocalFileSnapshot> local in context.LocalByPath)
            {
                bool isCaseOnlyRename = context.StateByPath.TryGetValue(local.Key, out SyncStateEntry? state)
                    && state.Kind == SyncEntryKind.File
                    && !string.Equals(state.RelativePath, local.Value.RelativePath, StringComparison.Ordinal);
                if (local.Value.IsCloudFilesOnlineOnlyPlaceholder
                    && (isCaseOnlyRename || !context.StateByPath.ContainsKey(local.Key))
                    && (isCaseOnlyRename || !context.RemoteByPath.ContainsKey(local.Key)))
                {
                    targets.Add(new OnlineOnlyPlaceholderMoveTarget(local.Key, local.Value));
                }
            }

            return targets;
        }

        private static IReadOnlyList<OnlineOnlyPlaceholderMoveMatch> FindUnambiguousOnlineOnlyPlaceholderMoveMatches(
            SyncRunOptions options,
            IReadOnlySet<string> scopedKeys,
            IReadOnlyList<OnlineOnlyPlaceholderMoveSource> sources,
            IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> targets)
        {
            List<OnlineOnlyPlaceholderMoveMatch> matches = [];
            foreach (OnlineOnlyPlaceholderMoveSource source in sources)
            {
                OnlineOnlyPlaceholderMoveTarget[] matchingTargets = targets
                    .Where(target => CanCoalesceOnlineOnlyPlaceholderMove(
                        source.State,
                        source.Remote.File,
                        target.Local,
                        CanUseScopedOnlineOnlyPlaceholderRename(
                            options,
                            scopedKeys,
                            source.SourceKey,
                            target.TargetKey,
                            source.State.RelativePath,
                            target.Local.RelativePath)))
                    .ToArray();
                if (matchingTargets.Length != 1)
                {
                    continue;
                }

                OnlineOnlyPlaceholderMoveTarget target = matchingTargets[0];
                int matchingSourceCount = sources.Count(
                    candidate => CanCoalesceOnlineOnlyPlaceholderMove(
                        candidate.State,
                        candidate.Remote.File,
                        target.Local,
                        CanUseScopedOnlineOnlyPlaceholderRename(
                            options,
                            scopedKeys,
                            candidate.SourceKey,
                            target.TargetKey,
                            candidate.State.RelativePath,
                            target.Local.RelativePath)));
                if (matchingSourceCount == 1)
                {
                    matches.Add(new OnlineOnlyPlaceholderMoveMatch(
                        source.SourceKey,
                        source.State,
                        source.Remote,
                        target.TargetKey,
                        target.Local));
                }
            }

            return matches;
        }

        private async Task ApplyOnlineOnlyPlaceholderMoveAsync(
            OnlineOnlyPlaceholderMoveContext context,
            OnlineOnlyPlaceholderMoveMatch match)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            NodeFileManifestDto? moved = await TryMoveOnlineOnlyPlaceholderRemoteFileAsync(context, match)
                .ConfigureAwait(false);
            if (moved is null)
            {
                return;
            }

            string sourcePath = match.SourceState.RelativePath;
            string targetPath = match.Local.RelativePath;
            bool movedAgain = fileIdReader is not null
                && fileIdReader.ReadFileId(context.SyncPair, targetPath) != moved.Id;
            SyncStateEntry? targetState = movedAgain
                ? BuildPlaceholderBaseline(
                    context.SyncPair,
                    targetPath,
                    moved,
                    new RemoteFilePlaceholderResult(
                        match.SourceState.PlaceholderIdentity,
                        match.SourceState.PlaceholderHydrationState))
                : await fileMaterializer.CreatePlaceholderStateAsync(
                    context.SyncPair,
                    context.Options,
                    targetPath,
                    moved,
                    context.CancellationToken,
                    match.SourceState.PlaceholderHydrationState)
                .ConfigureAwait(false);
            if (targetState is null)
            {
                throw new InvalidOperationException("Cloud Files placeholder refresh returned no state for " + targetPath + ".");
            }

            await SyncStateStorePathOperations.ReplaceEntryAsync(
                    stateStore,
                    context.SyncPair.SyncPairId,
                    sourcePath,
                    targetState,
                    context.CancellationToken)
                .ConfigureAwait(false);
            context.RemoteByPath.Remove(match.SourceKey);
            context.RemoteByPath[match.TargetKey] = new RemoteFileSnapshot
            {
                RelativePath = targetPath,
                File = moved,
            };
            context.StateByPath.Remove(match.SourceKey);
            context.StateByPath[match.TargetKey] = targetState;
            SyncActivityReporter.ReportActivity(context.Result, context.Options, SyncActivityKind.Moved, targetPath, "Moved from " + sourcePath + ".");
        }

        private async Task<NodeFileManifestDto?> TryMoveOnlineOnlyPlaceholderRemoteFileAsync(
            OnlineOnlyPlaceholderMoveContext context,
            OnlineOnlyPlaceholderMoveMatch match)
        {
            try
            {
                return await remoteFiles
                    .MoveFileAsync(
                        context.SyncPair.RemoteRootNodeId,
                        match.Local.RelativePath,
                        match.Remote.File,
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (IsPreconditionFailed(exception))
            {
                NodeFileManifestDto? latestRemoteFile = await fileTransfer.FindLatestRemoteFileAsync(
                        context.SyncPair,
                        match.SourceState.RelativePath,
                        context.CancellationToken)
                    .ConfigureAwait(false);
                if (latestRemoteFile is null)
                {
                    context.RemoteByPath.Remove(match.SourceKey);
                }
                else
                {
                    context.RemoteByPath[match.SourceKey] = new RemoteFileSnapshot
                    {
                        RelativePath = match.SourceState.RelativePath,
                        File = latestRemoteFile,
                    };
                }

                return null;
            }
            catch (HttpRequestException exception) when (IsMoveRollbackFailure(exception))
            {
                context.Result.RecordDeferredLocalPath(match.SourceState.RelativePath);
                context.Result.RecordDeferredLocalPath(match.Local.RelativePath);
                SyncActivityReporter.ReportActivity(
                    context.Result,
                    context.Options,
                    SyncActivityKind.Skipped,
                    match.Local.RelativePath,
                    "The remote server rejected the move. The placeholder will be re-scanned.");
                return null;
            }
        }

        private static bool CanCoalesceOnlineOnlyPlaceholderMove(
            SyncStateEntry sourceState,
            NodeFileManifestDto remoteFile,
            LocalFileSnapshot target,
            bool allowChangedFileName)
        {
            return (allowChangedFileName
                    || string.Equals(
                        Path.GetFileName(sourceState.RelativePath),
                        Path.GetFileName(target.RelativePath),
                        StringComparison.OrdinalIgnoreCase))
                && VirtualFilesPlaceholderAdoptionPolicy.CanAdopt(target, remoteFile);
        }

        private static bool CanUseScopedOnlineOnlyPlaceholderRename(
            SyncRunOptions options,
            IReadOnlySet<string> scopedKeys,
            string sourceKey,
            string targetKey,
            string sourcePath,
            string targetPath)
        {
            return !options.Scope.IsFull
                && scopedKeys.Contains(sourceKey)
                && scopedKeys.Contains(targetKey)
                && PathComparer.Equals(
                    GetParentPath(sourcePath),
                    GetParentPath(targetPath));
        }
    }
}
