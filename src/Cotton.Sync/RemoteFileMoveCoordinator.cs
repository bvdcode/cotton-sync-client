// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using static Cotton.Sync.SyncBaselineFactory;
using static Cotton.Sync.SyncFileStateEvaluator;

namespace Cotton.Sync
{
    internal class RemoteFileMoveCoordinator(
        ISyncStateStore stateStore,
        ILocalFileSyncWriter localWriter,
        SyncLocalContentHashResolver contentHashResolver,
        IRemoteFilePlaceholderWriter? placeholderWriter)
    {
        public async Task CoalesceAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            IDictionary<string, LocalFileSnapshot> localFilesByPath,
            IDictionary<string, RemoteFileSnapshot> remoteFilesByPath,
            IDictionary<string, SyncStateEntry> fileStateByPath,
            CancellationToken cancellationToken)
        {
            Dictionary<Guid, RemoteFileSnapshot> remoteFilesById =
                RemoteDirectoryMovePlanner.BuildUniqueRemoteFilesById(remoteFilesByPath.Values);
            List<RemoteFileMoveCandidate> candidates = FindCandidates(
                localFilesByPath,
                remoteFilesByPath,
                fileStateByPath,
                remoteFilesById);
            foreach (RemoteFileMoveCandidate candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ApplyAsync(
                        syncPair,
                        options,
                        result,
                        candidate,
                        localFilesByPath,
                        remoteFilesByPath,
                        fileStateByPath,
                        cancellationToken)
                    .ConfigureAwait(false);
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

        private async Task ApplyAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            RemoteFileMoveCandidate candidate,
            IDictionary<string, LocalFileSnapshot> localFilesByPath,
            IDictionary<string, RemoteFileSnapshot> remoteFilesByPath,
            IDictionary<string, SyncStateEntry> fileStateByPath,
            CancellationToken cancellationToken)
        {
            await contentHashResolver.EnsureForBaselineComparisonAsync(
                    candidate.Local,
                    candidate.State,
                    options,
                    cancellationToken)
                .ConfigureAwait(false);
            await localWriter.MoveFileAsync(
                    syncPair.LocalRootPath,
                    candidate.SourcePath,
                    candidate.TargetPath,
                    cancellationToken)
                .ConfigureAwait(false);

            SyncStateEntry movedState = await BuildMovedStateAsync(
                    syncPair,
                    candidate,
                    cancellationToken)
                .ConfigureAwait(false);
            await SyncStateStorePathOperations.ReplaceEntryAsync(
                    stateStore,
                    syncPair.SyncPairId,
                    candidate.SourcePath,
                    movedState,
                    cancellationToken)
                .ConfigureAwait(false);

            candidate.Local.RelativePath = candidate.TargetPath;
            candidate.Local.FullPath = Path.Combine(
                syncPair.LocalRootPath,
                candidate.TargetPath.Replace('/', Path.DirectorySeparatorChar));
            localFilesByPath.Remove(candidate.SourceKey);
            localFilesByPath[candidate.TargetKey] = candidate.Local;
            remoteFilesByPath.Remove(candidate.SourceKey);
            remoteFilesByPath[candidate.TargetKey] = candidate.Remote;
            fileStateByPath.Remove(candidate.SourceKey);
            fileStateByPath[candidate.TargetKey] = movedState;
            SyncActivityReporter.ReportActivity(
                result,
                options,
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
