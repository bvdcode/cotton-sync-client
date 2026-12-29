// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.SyncBaselineFactory;
using static Cotton.Sync.SyncFileStateEvaluator;

namespace Cotton.Sync
{
    internal class RemoteFileMoveCoordinator(
        ISyncStateStore stateStore,
        ILocalFileSyncWriter localWriter,
        SyncLocalContentHashResolver contentHashResolver,
        IRemoteFilePlaceholderWriter? placeholderWriter,
        ILogger logger)
    {
        public async Task CoalesceAsync(SyncRunContext context)
        {
            Dictionary<Guid, RemoteFileSnapshot> remoteFilesById =
                RemoteDirectoryMovePlanner.BuildUniqueRemoteFilesById(context.RemoteFilesByPath.Values);
            List<RemoteFileMoveCandidate> candidates = FindCandidates(
                context.LocalFilesByPath,
                context.RemoteFilesByPath,
                context.FileStateByPath,
                remoteFilesById);
            foreach (RemoteFileMoveCandidate candidate in candidates)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                await ApplyAsync(context, candidate).ConfigureAwait(false);
            }
        }

        private static List<RemoteFileMoveCandidate> FindCandidates(
            IDictionary<string, LocalFileSnapshot> localFilesByPath,
            IDictionary<string, RemoteFileSnapshot> remoteFilesByPath,
            IDictionary<string, SyncStateEntry> fileStateByPath,
            IReadOnlyDictionary<Guid, RemoteFileSnapshot> remoteFilesById)
        {
            List<RemoteFileMoveCandidate> candidates = [];
            foreach (KeyValuePair<string, SyncStateEntry> entry in fileStateByPath
                         .OrderBy(item => item.Value.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                if (!entry.Value.RemoteFileId.HasValue
                    || !localFilesByPath.TryGetValue(entry.Key, out LocalFileSnapshot? local)
                    || !remoteFilesById.TryGetValue(entry.Value.RemoteFileId.Value, out RemoteFileSnapshot? remote))
                {
                    continue;
                }

                if (local.IsCloudFilesOnlineOnlyPlaceholder)
                {
                    continue;
                }

                string sourcePath = entry.Value.RelativePath;
                string targetPath = remote.RelativePath;
                string sourceKey = SyncPath.ToKey(sourcePath);
                string targetKey = SyncPath.ToKey(targetPath);
                if (string.Equals(sourceKey, targetKey, StringComparison.OrdinalIgnoreCase)
                    || remoteFilesByPath.ContainsKey(sourceKey)
                    || localFilesByPath.ContainsKey(targetKey)
                    || fileStateByPath.ContainsKey(targetKey)
                    || candidates.Any(candidate => string.Equals(candidate.TargetKey, targetKey,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                candidates.Add(new RemoteFileMoveCandidate(
                    sourcePath,
                    targetPath,
                    sourceKey,
                    targetKey,
                    entry.Value,
                    local,
                    remote));
            }

            return candidates;
        }

        private async Task ApplyAsync(SyncRunContext context, RemoteFileMoveCandidate candidate)
        {
            try
            {
                await contentHashResolver.EnsureForBaselineComparisonAsync(
                        candidate.Local,
                        candidate.State,
                        context.Options,
                        context.CancellationToken)
                    .ConfigureAwait(false);
                await localWriter.MoveFileAsync(
                        context.SyncPair.LocalRootPath,
                        candidate.SourcePath,
                        candidate.TargetPath,
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }
            catch (LocalFileUnavailableException exception)
            {
                BusyLocalItemDeferral.Defer(context.Result, context.Options, logger, candidate.SourcePath, exception);
                context.Result.RecordDeferredLocalPath(candidate.TargetPath);
                return;
            }

            SyncStateEntry movedState = await BuildMovedStateAsync(
                    context.SyncPair,
                    candidate,
                    context.CancellationToken)
                .ConfigureAwait(false);
            await SyncStateStorePathOperations.ReplaceEntryAsync(
                    stateStore,
                    context.SyncPair.SyncPairId,
                    candidate.SourcePath,
                    movedState,
                    context.CancellationToken)
                .ConfigureAwait(false);

            candidate.Local.RelativePath = candidate.TargetPath;
            candidate.Local.FullPath = Path.Combine(
                context.SyncPair.LocalRootPath,
                candidate.TargetPath.Replace('/', Path.DirectorySeparatorChar));
            context.LocalFilesByPath.Remove(candidate.SourceKey);
            context.LocalFilesByPath[candidate.TargetKey] = candidate.Local;
            context.RemoteFilesByPath.Remove(candidate.SourceKey);
            context.RemoteFilesByPath[candidate.TargetKey] = candidate.Remote;
            context.FileStateByPath.Remove(candidate.SourceKey);
            context.FileStateByPath[candidate.TargetKey] = movedState;
            SyncActivityReporter.ReportActivity(
                context.Result,
                context.Options,
                SyncActivityKind.Moved,
                candidate.TargetPath,
                "Moved local file to follow the remote path.");
        }

        private async Task<SyncStateEntry> BuildMovedStateAsync(
            SyncPair syncPair,
            RemoteFileMoveCandidate candidate,
            CancellationToken cancellationToken)
        {
            if (syncPair.MaterializationMode == SyncPairMaterializationMode.WindowsVirtualFiles
                && candidate.Local.IsCloudFilesPlaceholder
                && placeholderWriter is not null)
            {
                RemoteFilePlaceholderResult placeholder = await placeholderWriter
                    .CreatePlaceholderAsync(
                        RemoteFilePlaceholderRequestFactory.Create(
                            syncPair,
                            candidate.TargetPath,
                            candidate.Remote.File,
                            candidate.State.PlaceholderHydrationState),
                        cancellationToken)
                    .ConfigureAwait(false);
                return BuildPlaceholderBaseline(
                    syncPair,
                    candidate.TargetPath,
                    candidate.Remote.File,
                    placeholder,
                    candidate.State.PlaceholderHydrationState);
            }

            return new SyncStateEntry
            {
                SyncPairId = syncPair.SyncPairId,
                RelativePath = SyncPath.Normalize(candidate.TargetPath),
                Kind = SyncEntryKind.File,
                LocalContentHash = candidate.State.LocalContentHash,
                LocalLastWriteUtc = candidate.State.LocalLastWriteUtc,
                LocalSizeBytes = candidate.State.LocalSizeBytes,
                RemoteSizeBytes = candidate.State.RemoteSizeBytes,
                RemoteNodeId = candidate.Remote.File.NodeId,
                RemoteFileId = candidate.State.RemoteFileId,
                RemoteFileManifestId = candidate.State.RemoteFileManifestId,
                RemoteOriginalNodeFileId = candidate.State.RemoteOriginalNodeFileId,
                RemoteContentHash = candidate.State.RemoteContentHash,
                RemoteETag = candidate.State.RemoteETag,
                PlaceholderIdentity = candidate.State.PlaceholderIdentity,
                PlaceholderHydrationState = candidate.State.PlaceholderHydrationState,
                SyncedAtUtc = DateTime.UtcNow,
            };
        }

        private record RemoteFileMoveCandidate(
            string SourcePath,
            string TargetPath,
            string SourceKey,
            string TargetKey,
            SyncStateEntry State,
            LocalFileSnapshot Local,
            RemoteFileSnapshot Remote);
    }
}
