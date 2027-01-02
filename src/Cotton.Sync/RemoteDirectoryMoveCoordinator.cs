// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.HeldSyncPaths;
using static Cotton.Sync.SyncBaselineFactory;
using static Cotton.Sync.SyncFileStateEvaluator;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class RemoteDirectoryMoveCoordinator(
        RemoteDirectoryMovePlanner planner,
        AppliedFolderMoves appliedFolderMoves,
        ILocalFileSyncWriter localWriter,
        ISyncStateStore stateStore,
        IRemoteDirectoryTreePopulationObserver? directoryPopulationObserver,
        IRemoteFilePlaceholderWriter? placeholderWriter,
        SyncLocalContentHashResolver contentHashResolver,
        ILogger logger)
    {
        public async Task CoalesceAsync(SyncRunContext context)
        {
            if (context.DirectoryStateByPath.Count == 0)
            {
                return;
            }

            Dictionary<Guid, RemoteDirectorySnapshot> remoteDirectoriesById =
                RemoteDirectoryMovePlanner.BuildUniqueRemoteDirectoriesById(
                context.RemoteDirectoriesByPath.Values);
            Dictionary<Guid, RemoteFileSnapshot> remoteFilesById =
                RemoteDirectoryMovePlanner.BuildUniqueRemoteFilesById(context.RemoteFilesByPath.Values);
            List<RemoteDirectoryMoveCandidate> accepted = planner.FindRemoteDirectoryMoveCandidates(
                context.LocalDirectoriesByPath,
                context.LocalFilesByPath,
                context.DirectoryStateByPath,
                context.FileStateByPath,
                remoteDirectoriesById,
                remoteFilesById,
                context.CancellationToken);
            HashSet<string> held = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> missingFolders = MissingLocalFolders.Find(context);
            foreach (RemoteDirectoryMoveCandidate candidate in accepted)
            {
                if (IsHeld(candidate.TargetKey, missingFolders))
                {
                    held.Add(candidate.SourceKey);
                    held.Add(candidate.TargetKey);
                    BusyLocalItemDeferral.HoldSubtrees(context, held);
                    continue;
                }

                if (IsHeld(candidate.SourceKey, held)
                    || !await TryMoveLocalDirectoryAsync(context, candidate, held).ConfigureAwait(false))
                {
                    continue;
                }

                await ApplyRemoteDirectoryMoveAsync(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    candidate,
                    context.LocalDirectoriesByPath,
                    context.LocalFilesByPath,
                    context.DirectoryStateByPath,
                    context.FileStateByPath,
                    remoteDirectoriesById,
                    remoteFilesById,
                    context.CancellationToken).ConfigureAwait(false);
            }
        }

        private async Task<bool> TryMoveLocalDirectoryAsync(
            SyncRunContext context,
            RemoteDirectoryMoveCandidate candidate,
            HashSet<string> held)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                await EnsureRemoteDirectoryMoveLocalHashesAsync(
                    context.SyncPair,
                    context.Options,
                    candidate,
                    context.LocalFilesByPath,
                    context.FileStateByPath,
                    context.CancellationToken).ConfigureAwait(false);
                await localWriter.MoveDirectoryAsync(
                    context.SyncPair.LocalRootPath,
                    candidate.SourcePath,
                    candidate.TargetPath,
                    context.CancellationToken).ConfigureAwait(false);
                appliedFolderMoves.Record(context.SyncPair.SyncPairId, candidate.SourcePath, candidate.TargetPath);
                return true;
            }
            catch (LocalFileUnavailableException exception)
            {
                held.Add(candidate.SourceKey);
                held.Add(candidate.TargetKey);
                BusyLocalItemDeferral.DeferSubtrees(context, logger, candidate.SourcePath, held, exception);
                return false;
            }
        }

        private async Task ApplyRemoteDirectoryMoveAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            RemoteDirectoryMoveCandidate candidate,
            IDictionary<string, LocalDirectorySnapshot> localDirectoriesByPath,
            IDictionary<string, LocalFileSnapshot> localFilesByPath,
            IDictionary<string, SyncStateEntry> directoryStateByPath,
            IDictionary<string, SyncStateEntry> fileStateByPath,
            IReadOnlyDictionary<Guid, RemoteDirectorySnapshot> remoteDirectoriesById,
            IReadOnlyDictionary<Guid, RemoteFileSnapshot> remoteFilesById,
            CancellationToken cancellationToken)
        {
            RemoteDirectoryMovePlanner.MoveLocalDirectoryLookups(
                syncPair.LocalRootPath,
                candidate,
                localDirectoriesByPath);
            RemoteDirectoryMovePlanner.MoveLocalFileLookups(
                syncPair.LocalRootPath,
                candidate,
                localFilesByPath);

            List<KeyValuePair<string, SyncStateEntry>> movedDirectoryStates = directoryStateByPath
                .Where(entry => IsSameOrDescendantPathKey(entry.Key, candidate.SourceKey))
                .OrderBy(entry => GetPathDepth(entry.Value.RelativePath))
                .ToList();
            await NotifyRemoteDirectoryMovePopulationAsync(
                syncPair,
                candidate,
                movedDirectoryStates,
                remoteDirectoriesById,
                cancellationToken).ConfigureAwait(false);
            List<(string SourcePath, SyncStateEntry Replacement)> directoryReplacements =
                BuildRemoteDirectoryMoveStates(
                    syncPair,
                    candidate,
                    movedDirectoryStates,
                    remoteDirectoriesById);
            List<(string SourcePath, SyncStateEntry Replacement)> fileReplacements = await BuildRemoteFileMoveStatesAsync(
                syncPair,
                options,
                candidate,
                localFilesByPath,
                fileStateByPath,
                remoteFilesById,
                cancellationToken).ConfigureAwait(false);
            List<string> sourcePaths = directoryReplacements
                .Concat(fileReplacements)
                .Select(static item => item.SourcePath)
                .ToList();
            List<SyncStateEntry> replacements = directoryReplacements
                .Concat(fileReplacements)
                .Select(static item => item.Replacement)
                .ToList();
            await SyncStateStorePathOperations.ReplaceEntriesAsync(
                    stateStore,
                    syncPair.SyncPairId,
                    sourcePaths,
                    replacements,
                    cancellationToken)
                .ConfigureAwait(false);
            ApplyStateReplacements(directoryStateByPath, directoryReplacements);
            ApplyStateReplacements(fileStateByPath, fileReplacements);
            SyncActivityReporter.Record(
                result,
                options,
                SyncActivityKind.Moved,
                candidate.TargetPath,
                "Moved local folder to follow the remote folder path.");
        }

        private async Task NotifyRemoteDirectoryMovePopulationAsync(
            SyncPair syncPair,
            RemoteDirectoryMoveCandidate candidate,
            IEnumerable<KeyValuePair<string, SyncStateEntry>> movedDirectoryStates,
            IReadOnlyDictionary<Guid, RemoteDirectorySnapshot> remoteDirectoriesById,
            CancellationToken cancellationToken)
        {
            if (syncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles
                || directoryPopulationObserver is null)
            {
                return;
            }

            List<RemoteDirectoryMaterializationRequest> directoryRequests = movedDirectoryStates
                .Select(entry =>
                {
                    RemoteDirectorySnapshot remote = remoteDirectoriesById[entry.Value.RemoteNodeId!.Value];
                    string targetPath = ReplacePathPrefix(
                        entry.Value.RelativePath,
                        candidate.SourcePath,
                        candidate.TargetPath);
                    return SyncDirectoryReconciler.CreateRemoteDirectoryMaterializationRequest(
                        syncPair,
                        targetPath,
                        remote.Node);
                })
                .ToList();
            await directoryPopulationObserver
                .AfterDirectoryTreePopulationAsync(directoryRequests, cancellationToken)
                .ConfigureAwait(false);
        }

        private static List<(string SourcePath, SyncStateEntry Replacement)> BuildRemoteDirectoryMoveStates(
            SyncPair syncPair,
            RemoteDirectoryMoveCandidate candidate,
            IEnumerable<KeyValuePair<string, SyncStateEntry>> movedDirectoryStates,
            IReadOnlyDictionary<Guid, RemoteDirectorySnapshot> remoteDirectoriesById)
        {
            List<(string SourcePath, SyncStateEntry Replacement)> replacements = [];
            foreach (KeyValuePair<string, SyncStateEntry> entry in movedDirectoryStates)
            {
                string targetPath = ReplacePathPrefix(
                    entry.Value.RelativePath,
                    candidate.SourcePath,
                    candidate.TargetPath);
                RemoteDirectorySnapshot remote = remoteDirectoriesById[entry.Value.RemoteNodeId!.Value];
                SyncStateEntry movedState = BuildDirectoryBaseline(syncPair, targetPath, remote.Node);
                replacements.Add((entry.Value.RelativePath, movedState));
            }

            return replacements;
        }

        private async Task<List<(string SourcePath, SyncStateEntry Replacement)>> BuildRemoteFileMoveStatesAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            RemoteDirectoryMoveCandidate candidate,
            IDictionary<string, LocalFileSnapshot> localFilesByPath,
            IDictionary<string, SyncStateEntry> fileStateByPath,
            IReadOnlyDictionary<Guid, RemoteFileSnapshot> remoteFilesById,
            CancellationToken cancellationToken)
        {
            List<(string SourcePath, SyncStateEntry Replacement)> replacements = [];
            List<KeyValuePair<string, SyncStateEntry>> movedFileStates = fileStateByPath
                .Where(entry => IsSameOrDescendantPathKey(entry.Key, candidate.SourceKey))
                .OrderBy(entry => entry.Value.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (KeyValuePair<string, SyncStateEntry> entry in movedFileStates)
            {
                string targetPath = ReplacePathPrefix(
                    entry.Value.RelativePath,
                    candidate.SourcePath,
                    candidate.TargetPath);
                string targetKey = SyncPath.ToKey(targetPath);
                RemoteFileSnapshot remote = remoteFilesById[entry.Value.RemoteFileId!.Value];
                LocalFileSnapshot local = localFilesByPath[targetKey];
                SyncStateEntry movedState = await BuildMovedRemoteFileStateAsync(
                    syncPair,
                    options,
                    targetPath,
                    local,
                    remote.File,
                    entry.Value,
                    cancellationToken).ConfigureAwait(false);
                replacements.Add((entry.Value.RelativePath, movedState));
            }

            return replacements;
        }

        private async Task EnsureRemoteDirectoryMoveLocalHashesAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            RemoteDirectoryMoveCandidate candidate,
            IDictionary<string, LocalFileSnapshot> localFilesByPath,
            IDictionary<string, SyncStateEntry> fileStateByPath,
            CancellationToken cancellationToken)
        {
            foreach (KeyValuePair<string, SyncStateEntry> entry in fileStateByPath
                         .Where(entry => IsSameOrDescendantPathKey(entry.Key, candidate.SourceKey)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!localFilesByPath.TryGetValue(entry.Key, out LocalFileSnapshot? local)
                    || IsLocalOnlineOnlyPlaceholderBaseline(syncPair, local, entry.Value)
                    || string.IsNullOrWhiteSpace(entry.Value.LocalContentHash))
                {
                    continue;
                }

                await contentHashResolver.EnsureAsync(local, options, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task<SyncStateEntry> BuildMovedRemoteFileStateAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            string targetPath,
            LocalFileSnapshot local,
            NodeFileManifestDto remoteFile,
            SyncStateEntry previousState,
            CancellationToken cancellationToken)
        {
            bool localMatchesBaseline = IsLocalOnlineOnlyPlaceholderBaseline(syncPair, local, previousState);
            if (!localMatchesBaseline && !string.IsNullOrWhiteSpace(previousState.LocalContentHash))
            {
                await contentHashResolver.EnsureAsync(local, options, cancellationToken).ConfigureAwait(false);
                localMatchesBaseline = ContentMatches(local.ContentHash, previousState.LocalContentHash)
                    && (!previousState.LocalSizeBytes.HasValue || local.SizeBytes == previousState.LocalSizeBytes.Value);
            }

            if (syncPair.MaterializationMode == SyncPairMaterializationMode.WindowsVirtualFiles
                && local.IsCloudFilesPlaceholder
                && localMatchesBaseline
                && placeholderWriter is not null)
            {
                RemoteFilePlaceholderResult placeholder = await placeholderWriter
                    .CreatePlaceholderAsync(
                        RemoteFilePlaceholderRequestFactory.Create(
                            syncPair,
                            targetPath,
                            remoteFile,
                            previousState.PlaceholderHydrationState),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (placeholder.LocalSizeBytes.HasValue)
                {
                    local.SizeBytes = placeholder.LocalSizeBytes.Value;
                }

                if (placeholder.LocalLastWriteUtc.HasValue)
                {
                    local.LastWriteUtc = placeholder.LocalLastWriteUtc.Value.ToUniversalTime();
                }

                return BuildPlaceholderBaseline(
                    syncPair,
                    targetPath,
                    remoteFile,
                    placeholder,
                    previousState.PlaceholderHydrationState);
            }

            return new SyncStateEntry
            {
                SyncPairId = syncPair.SyncPairId,
                RelativePath = SyncPath.Normalize(targetPath),
                Kind = SyncEntryKind.File,
                LocalContentHash = previousState.LocalContentHash,
                LocalLastWriteUtc = previousState.LocalLastWriteUtc,
                LocalSizeBytes = previousState.LocalSizeBytes,
                RemoteSizeBytes = previousState.RemoteSizeBytes,
                RemoteNodeId = remoteFile.NodeId,
                RemoteFileId = previousState.RemoteFileId,
                RemoteFileManifestId = previousState.RemoteFileManifestId,
                RemoteOriginalNodeFileId = previousState.RemoteOriginalNodeFileId,
                RemoteContentHash = previousState.RemoteContentHash,
                RemoteETag = previousState.RemoteETag,
                PlaceholderIdentity = previousState.PlaceholderIdentity,
                PlaceholderHydrationState = previousState.PlaceholderHydrationState,
                SyncedAtUtc = DateTime.UtcNow,
            };
        }

        private static void ApplyStateReplacements(
            IDictionary<string, SyncStateEntry> stateByPath,
            IEnumerable<(string SourcePath, SyncStateEntry Replacement)> replacements)
        {
            foreach ((string sourcePath, SyncStateEntry replacement) in replacements)
            {
                string sourceKey = SyncPath.ToKey(sourcePath);
                string targetKey = SyncPath.ToKey(replacement.RelativePath);
                stateByPath.Remove(sourceKey);
                stateByPath[targetKey] = replacement;
            }
        }
    }
}
