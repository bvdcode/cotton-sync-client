// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sdk;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.LocalUploadPolicy;
using static Cotton.Sync.RemoteSyncErrorClassifier;
using static Cotton.Sync.SyncBaselineFactory;
using static Cotton.Sync.SyncFileStateEvaluator;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class SyncLocalFileMoveCoordinator(
        SyncLocalContentHashResolver contentHashResolver,
        IRemoteFileSynchronizer remoteFiles,
        SyncRemoteFileTransfer fileTransfer,
        ISyncStateStore stateStore,
        ILocalFileSyncWriter localWriter,
        ILogger logger)
    {
        public async Task CoalesceAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath,
            CancellationToken cancellationToken)
        {
            List<KeyValuePair<string, SyncStateEntry>> moveSources = FindLocalMoveSources(
                options.Scope, localByPath, remoteByPath, stateByPath);
            if (moveSources.Count == 0)
            {
                return;
            }

            IReadOnlyDictionary<string, string> knownTargets = LocalRenameTargetResolver.Resolve(
                moveSources, options.Scope.LocalRenames);
            await CoalesceKnownTargetsAsync(syncPair, options, result, moveSources, knownTargets,
                localByPath, remoteByPath, stateByPath, cancellationToken).ConfigureAwait(false);

            Dictionary<MoveCandidateKey, Queue<LocalFileSnapshot>> candidates =
                await BuildLocalMoveCandidateBucketsAsync(
                        localByPath,
                        remoteByPath,
                        stateByPath,
                        options,
                        result,
                        cancellationToken)
                    .ConfigureAwait(false);
            DeferMovesWithUnavailableTargets(result, moveSources, localByPath, remoteByPath, stateByPath);
            if (candidates.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<string, SyncStateEntry> source in moveSources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (result.IsLocalPathDeferred(source.Key)
                    || knownTargets.ContainsKey(source.Key)
                    || !remoteByPath.TryGetValue(source.Key, out RemoteFileSnapshot? remote)
                    || GetBaselineContent(source.Value) is not { } candidateKey)
                {
                    continue;
                }

                if (!candidates.TryGetValue(candidateKey, out Queue<LocalFileSnapshot>? bucket)
                    || !TryDequeueCurrentCandidate(bucket, remoteByPath, stateByPath, out LocalFileSnapshot? local))
                {
                    continue;
                }

                await MoveRemoteFileAsync(
                    syncPair,
                    options,
                    result,
                    source.Key,
                    source.Value,
                    local,
                    remote,
                    remoteByPath,
                    stateByPath,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        private static void DeferMovesWithUnavailableTargets(
            SyncRunResult result,
            IReadOnlyList<KeyValuePair<string, SyncStateEntry>> moveSources,
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath)
        {
            bool hasUnavailableTarget = localByPath.Any(local =>
                !stateByPath.ContainsKey(local.Key)
                && !remoteByPath.ContainsKey(local.Key)
                && result.IsLocalPathDeferred(local.Key));
            if (!hasUnavailableTarget)
            {
                return;
            }

            foreach (KeyValuePair<string, SyncStateEntry> source in moveSources)
            {
                if (stateByPath.ContainsKey(source.Key))
                {
                    result.RecordDeferredLocalPath(source.Value.RelativePath);
                }
            }
        }

        private async Task CoalesceKnownTargetsAsync(
            SyncPair syncPair, SyncRunOptions options, SyncRunResult result,
            IReadOnlyList<KeyValuePair<string, SyncStateEntry>> moveSources,
            IReadOnlyDictionary<string, string> knownTargets,
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath,
            CancellationToken cancellationToken)
        {
            foreach (KeyValuePair<string, SyncStateEntry> source in moveSources)
            {
                if (!knownTargets.TryGetValue(source.Key, out string? targetKey)
                    || !localByPath.TryGetValue(targetKey, out LocalFileSnapshot? local)
                    || local.IsCloudFilesOnlineOnlyPlaceholder)
                {
                    continue;
                }

                bool isCaseOnlyRename = string.Equals(source.Key, targetKey, StringComparison.Ordinal)
                    && !string.Equals(source.Value.RelativePath, local.RelativePath, StringComparison.Ordinal);
                if (!isCaseOnlyRename
                    && (stateByPath.ContainsKey(targetKey) || remoteByPath.ContainsKey(targetKey)))
                {
                    continue;
                }

                try
                {
                    await contentHashResolver.EnsureAsync(local, options, cancellationToken).ConfigureAwait(false);
                }
                catch (LocalFileUnavailableException exception)
                {
                    ReportUnavailable(result, options, local.RelativePath, exception);
                    result.RecordDeferredLocalPath(source.Value.RelativePath);
                    continue;
                }

                await MoveRemoteFileAsync(syncPair, options, result, source.Key, source.Value, local,
                    remoteByPath[source.Key], remoteByPath, stateByPath, cancellationToken).ConfigureAwait(false);
            }
        }

        private static List<KeyValuePair<string, SyncStateEntry>> FindLocalMoveSources(
            SyncRunScope scope,
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath)
        {
            List<KeyValuePair<string, SyncStateEntry>> result = new List<KeyValuePair<string, SyncStateEntry>>();
            IReadOnlySet<string> removedKeys = BuildExactScopedPathKeys(
                scope.LocalDeletedPaths.Concat(scope.LocalRenames.Select(static rename => rename.SourcePath)));
            foreach (KeyValuePair<string, SyncStateEntry> state in stateByPath)
            {
                bool localPathMatchesState = localByPath.TryGetValue(state.Key, out LocalFileSnapshot? local)
                    && string.Equals(local.RelativePath, state.Value.RelativePath, StringComparison.Ordinal);
                if (state.Value.Kind != SyncEntryKind.File
                    || GetBaselineContent(state.Value) is null
                    || (IsOnlineOnlyPlaceholderState(state.Value) && !removedKeys.Contains(state.Key))
                    || localPathMatchesState
                    || !remoteByPath.TryGetValue(state.Key, out RemoteFileSnapshot? remote)
                    || !RemoteMatchesBaseline(remote.File, state.Value))
                {
                    continue;
                }

                result.Add(state);
            }

            return result;
        }

        private static MoveCandidateKey? GetBaselineContent(SyncStateEntry state)
        {
            (string? hash, long? size) = IsOnlineOnlyPlaceholderState(state)
                ? (state.RemoteContentHash, state.RemoteSizeBytes)
                : (state.LocalContentHash, state.LocalSizeBytes);
            return string.IsNullOrWhiteSpace(hash) || !size.HasValue ? null : new MoveCandidateKey(hash, size.Value);
        }

        private async Task<Dictionary<MoveCandidateKey, Queue<LocalFileSnapshot>>> BuildLocalMoveCandidateBucketsAsync(
            IReadOnlyDictionary<string, LocalFileSnapshot> localByPath,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath,
            SyncRunOptions options,
            SyncRunResult result,
            CancellationToken cancellationToken)
        {
            Dictionary<MoveCandidateKey, Queue<LocalFileSnapshot>> candidates = new Dictionary<MoveCandidateKey, Queue<LocalFileSnapshot>>();
            foreach (KeyValuePair<string, LocalFileSnapshot> local in localByPath)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stateByPath.ContainsKey(local.Key) || remoteByPath.ContainsKey(local.Key))
                {
                    continue;
                }

                if (local.Value.IsCloudFilesOnlineOnlyPlaceholder)
                {
                    continue;
                }

                if (result.IsLocalPathDeferred(local.Value.RelativePath))
                {
                    continue;
                }

                if (ShouldDefer(local.Value, options, out TimeSpan remainingQuietTime))
                {
                    ReportDeferred(result, options, local.Value.RelativePath, remainingQuietTime);
                    continue;
                }

                try
                {
                    await contentHashResolver.EnsureAsync(local.Value, options, cancellationToken).ConfigureAwait(false);
                }
                catch (LocalFileUnavailableException exception)
                {
                    ReportUnavailable(result, options, local.Value.RelativePath, exception);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(local.Value.ContentHash))
                {
                    continue;
                }

                MoveCandidateKey candidateKey = new MoveCandidateKey(local.Value.ContentHash, local.Value.SizeBytes);
                if (!candidates.TryGetValue(candidateKey, out Queue<LocalFileSnapshot>? bucket))
                {
                    bucket = new Queue<LocalFileSnapshot>();
                    candidates[candidateKey] = bucket;
                }

                bucket.Enqueue(local.Value);
            }

            return candidates;
        }

        private static bool TryDequeueCurrentCandidate(
            Queue<LocalFileSnapshot> bucket,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath,
            out LocalFileSnapshot local)
        {
            while (bucket.Count > 0)
            {
                LocalFileSnapshot candidate = bucket.Dequeue();
                string key = SyncPath.ToKey(candidate.RelativePath);
                if (!remoteByPath.ContainsKey(key) && !stateByPath.ContainsKey(key))
                {
                    local = candidate;
                    return true;
                }
            }

            local = null!;
            return false;
        }

        private async Task MoveRemoteFileAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            string sourceKey,
            SyncStateEntry sourceState,
            LocalFileSnapshot local,
            RemoteFileSnapshot remote,
            IDictionary<string, RemoteFileSnapshot> remoteByPath,
            IDictionary<string, SyncStateEntry> stateByPath,
            CancellationToken cancellationToken)
        {
            string sourcePath = sourceState.RelativePath;
            string targetPath = local.RelativePath;
            NodeFileManifestDto moved;
            try
            {
                moved = await remoteFiles
                    .MoveFileAsync(syncPair.RemoteRootNodeId, targetPath, remote.File, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (IsPreconditionFailed(exception))
            {
                NodeFileManifestDto? latestRemoteFile = await fileTransfer.FindLatestRemoteFileAsync(syncPair, sourcePath, cancellationToken).ConfigureAwait(false);
                if (latestRemoteFile is null)
                {
                    remoteByPath.Remove(sourceKey);
                }
                else
                {
                    remoteByPath[sourceKey] = new RemoteFileSnapshot
                    {
                        RelativePath = sourcePath,
                        File = latestRemoteFile,
                    };
                }

                return;
            }
            catch (HttpRequestException exception) when (IsMoveRollbackFailure(exception))
            {
                await RestoreLocalMoveAfterRemoteFailureAsync(
                        syncPair,
                        options,
                        result,
                        sourcePath,
                        targetPath,
                        local,
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (HttpRequestException exception) when (IsTransient(exception))
            {
                DeferMove(result, options, sourcePath, targetPath, exception);
                return;
            }
            catch (CottonApiException exception) when (IsTransient(exception))
            {
                DeferMove(result, options, sourcePath, targetPath, exception);
                return;
            }

            string targetKey = SyncPath.ToKey(targetPath);
            MoveCandidateKey? baseline = GetBaselineContent(sourceState);
            bool contentUnchanged = ContentMatches(local.ContentHash, baseline?.ContentHash);
            SyncStateEntry targetState = BuildBaseline(syncPair, targetPath,
                baseline?.ContentHash,
                contentUnchanged ? local.LastWriteUtc : sourceState.LocalLastWriteUtc,
                contentUnchanged ? local.SizeBytes : baseline?.SizeBytes,
                moved);
            await SyncStateStorePathOperations.ReplaceEntryAsync(
                    stateStore,
                    syncPair.SyncPairId,
                    sourcePath,
                    targetState,
                    cancellationToken)
                .ConfigureAwait(false);
            remoteByPath.Remove(sourceKey);
            remoteByPath[targetKey] = new RemoteFileSnapshot
            {
                RelativePath = targetPath,
                File = moved,
            };
            stateByPath.Remove(sourceKey);
            stateByPath[targetKey] = targetState;
            SyncActivityReporter.ReportActivity(result, options, SyncActivityKind.Moved, targetPath, "Moved from " + sourcePath + ".");
        }

        private async Task RestoreLocalMoveAfterRemoteFailureAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            string sourcePath,
            string targetPath,
            LocalFileSnapshot local,
            CancellationToken cancellationToken)
        {
            if (!local.IsCloudFilesOnlineOnlyPlaceholder)
            {
                try
                {
                    await localWriter.MoveFileAsync(
                            syncPair.LocalRootPath,
                            targetPath,
                            sourcePath,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(
                        exception,
                        "Could not restore local file move from {TargetPath} to {SourcePath} after remote rejection.",
                        targetPath,
                        sourcePath);
                    result.RecordActionRequired(
                        "The remote server rejected a file move and the local file could not be restored at "
                        + sourcePath + ".");
                    return;
                }
            }

            result.RecordDeferredLocalPath(sourcePath);
            result.RecordDeferredLocalPath(targetPath);
            SyncActivityReporter.ReportActivity(
                result,
                options,
                SyncActivityKind.Skipped,
                targetPath,
                "The remote server rejected the move. The local file was restored and will be re-scanned.");
        }

        private void DeferMove(
            SyncRunResult result,
            SyncRunOptions options,
            string sourcePath,
            string targetPath,
            Exception exception)
        {
            result.RecordDeferredLocalPath(sourcePath);
            RemoteFailureDeferral.Defer(result, options, logger, targetPath, exception);
        }
    }
}
