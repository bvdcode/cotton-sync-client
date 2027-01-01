// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Cotton.Sdk;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.LocalUploadPolicy;
using static Cotton.Sync.SyncFileStateEvaluator;
using static Cotton.Sync.SyncPathOperations;
using static Cotton.Sync.SyncRunProgressReporter;
using static Cotton.Sync.SyncTransferPlanner;

namespace Cotton.Sync
{
    internal class SyncFilePhaseRunner(
        SyncFileReconciler fileReconciler,
        SyncNewFileUploader newFileUploader,
        InitialVirtualFilesFileBatchProcessor placeholderBatchProcessor,
        IRemoteFilePlaceholderPopulationObserver? populationObserver,
        ILogger logger)
    {
        public async Task<SyncFilePhaseResult> RunAsync(
            SyncRunContext context,
            SyncDeletePlan deletePlan)
        {
            IReadOnlyList<string> pathKeys = BuildPathKeys(
                context.LocalFilesByPath.Keys,
                context.RemoteFilesByPath.Keys,
                context.FileStateByPath.Keys);
            if (deletePlan.ScopedDirectoryDelete is not null)
            {
                pathKeys = pathKeys.Where(key => !deletePlan.ScopedDirectoryDelete.CoversFile(key)).ToArray();
            }
            long plannedTransferBytesTotal = Preflight(context, pathKeys);
            SyncFileReconciliationProgress progress = new(plannedTransferBytesTotal);
            IReadOnlyDictionary<SyncRunProgressStage, int> fileCountsByStage = CountFileRunProgressStages(
                context,
                pathKeys);
            List<string> newPlaceholderKeys = [];
            List<string> newUploadKeys = [];
            foreach (string key in pathKeys)
            {
                if (NeedsOnlyNewPlaceholder(context, key))
                {
                    newPlaceholderKeys.Add(key);
                    continue;
                }

                if (SyncNewFileUploader.CanUpload(context, key))
                {
                    newUploadKeys.Add(key);
                    continue;
                }

                await UploadNewFilesAsync().ConfigureAwait(false);
                await ReconcileAsync(key, () => ReconcileChangeAsync(context, deletePlan, key)).ConfigureAwait(false);
            }

            await UploadNewFilesAsync().ConfigureAwait(false);
            await CreateNewPlaceholdersAsync(context, progress, fileCountsByStage, pathKeys.Count, newPlaceholderKeys)
                .ConfigureAwait(false);

            return new SyncFilePhaseResult(pathKeys, progress.FilesCompleted, plannedTransferBytesTotal);

            async Task UploadNewFilesAsync()
            {
                await newFileUploader.UploadAsync(
                        context,
                        newUploadKeys,
                        deletePlan.MissingPlaceholderHashes,
                        ReconcileAsync,
                        key => ReconcileChangeAsync(context, deletePlan, key))
                    .ConfigureAwait(false);
                newUploadKeys.Clear();
            }

            Task ReconcileAsync(string key, Func<Task> reconcileAsync) => ReconcileSyncFileAsync(
                context,
                progress,
                fileCountsByStage,
                pathKeys.Count,
                key,
                reconcileAsync);
        }

        private bool NeedsOnlyNewPlaceholder(SyncRunContext context, string pathKey)
        {
            return placeholderBatchProcessor.SupportsBatchWriting
                && context.SyncPair.MaterializationMode == SyncPairMaterializationMode.WindowsVirtualFiles
                && context.RemoteFilesByPath.ContainsKey(pathKey)
                && !context.FileStateByPath.ContainsKey(pathKey)
                && (!context.LocalFilesByPath.TryGetValue(pathKey, out LocalFileSnapshot? local)
                    || local.IsCloudFilesOnlineOnlyPlaceholder);
        }

        private async Task CreateNewPlaceholdersAsync(
            SyncRunContext context,
            SyncFileReconciliationProgress progress,
            IReadOnlyDictionary<SyncRunProgressStage, int> fileCountsByStage,
            int fileCount,
            IReadOnlyCollection<string> pathKeys)
        {
            if (pathKeys.Count == 0)
            {
                return;
            }

            SyncRunOptions options = context.Options;
            List<SyncStateEntry> pendingStates = [];
            using IDisposable? providerWriteBurst = populationObserver
                ?.BeginPopulation(context.SyncPair.SyncPairId, context.SyncPair.LocalRootPath);
            try
            {
                foreach (string[] keys in pathKeys.Chunk(
                             options.InitialVirtualFilesPlaceholderBatchSize * options.InitialVirtualFilesPlaceholderConcurrency))
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    IReadOnlyList<InitialVirtualFilesFileWorkResult>[] batchResults = await Task.WhenAll(keys
                            .Select(key => context.RemoteFilesByPath[key])
                            .Where(remote => !context.Result.IsLocalPathDeferred(remote.RelativePath))
                            .Chunk(options.InitialVirtualFilesPlaceholderBatchSize)
                            .Select(batch => placeholderBatchProcessor.ProcessBatchAsync(
                                context.SyncPair,
                                options,
                                batch,
                                context.CancellationToken)))
                        .ConfigureAwait(false);
                    foreach (InitialVirtualFilesFileWorkResult workResult in batchResults.SelectMany(static batch => batch))
                    {
                        if (workResult.State is not null)
                        {
                            pendingStates.Add(workResult.State);
                        }

                        SyncActivityReporter.ReportActivity(
                            context.Result,
                            options,
                            workResult.ActivityKind,
                            workResult.RelativePath,
                            workResult.Details,
                            workResult.RequiresUserAction);
                    }

                    if (pendingStates.Count >= options.InitialVirtualFilesStateBatchSize)
                    {
                        await placeholderBatchProcessor.FlushInitialVirtualFilesStateBatchAsync(
                                pendingStates,
                                context.CancellationToken)
                            .ConfigureAwait(false);
                    }

                    await CompleteNewPlaceholdersAsync(context, progress, fileCountsByStage, fileCount, keys)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                await placeholderBatchProcessor.FlushInitialVirtualFilesStateBatchAsync(pendingStates, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }

        private static async Task CompleteNewPlaceholdersAsync(
            SyncRunContext context,
            SyncFileReconciliationProgress progress,
            IReadOnlyDictionary<SyncRunProgressStage, int> fileCountsByStage,
            int fileCount,
            IEnumerable<string> pathKeys)
        {
            foreach (string pathKey in pathKeys)
            {
                RemoteFileSnapshot remote = context.RemoteFilesByPath[pathKey];
                context.LocalFilesByPath.TryGetValue(pathKey, out LocalFileSnapshot? local);
                SyncRunProgressStage stage = ResolveFileRunProgressStage(context.SyncPair, local, remote, state: null);
                progress.CompleteFile(stage, Estimate(context.SyncPair, local, remote, state: null).TransferBytes);
                ReportSyncFileProgress(context, progress, stage, fileCountsByStage[stage], remote.RelativePath);
                await YieldAfterLargeBatchAsync(
                        context.Options,
                        progress.FilesCompleted,
                        fileCount,
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }
        }

        private async Task ReconcileSyncFileAsync(
            SyncRunContext context,
            SyncFileReconciliationProgress progress,
            IReadOnlyDictionary<SyncRunProgressStage, int> fileCountsByStage,
            int fileCount,
            string pathKey,
            Func<Task> reconcileAsync)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            context.LocalFilesByPath.TryGetValue(pathKey, out LocalFileSnapshot? local);
            context.RemoteFilesByPath.TryGetValue(pathKey, out RemoteFileSnapshot? remote);
            context.FileStateByPath.TryGetValue(pathKey, out SyncStateEntry? state);
            string relativePath = local?.RelativePath ?? remote?.RelativePath ?? state?.RelativePath ?? pathKey;
            SyncRunProgressStage progressStage = ResolveFileRunProgressStage(context.SyncPair, local, remote, state);
            int stageFileCount = fileCountsByStage[progressStage];
            long plannedTransferBytes = Estimate(context.SyncPair, local, remote, state).TransferBytes;
            ReportSyncFileProgress(context, progress, progressStage, stageFileCount, relativePath);
            if (!context.Result.IsLocalPathDeferred(relativePath))
            {
                try
                {
                    await reconcileAsync().ConfigureAwait(false);
                }
                catch (LocalFileUnavailableException exception) when (!exception.RequiresExclusiveAccess)
                {
                    ReportUnavailable(context.Result, context.Options, relativePath, exception);
                }
                catch (HttpRequestException exception) when (RemoteSyncErrorClassifier.IsTransient(exception))
                {
                    RemoteFailureDeferral.Defer(context.Result, context.Options, logger, relativePath, exception);
                }
                catch (CottonApiException exception) when (RemoteSyncErrorClassifier.IsTransient(exception))
                {
                    RemoteFailureDeferral.Defer(context.Result, context.Options, logger, relativePath, exception);
                }
            }

            progress.CompleteFile(progressStage, plannedTransferBytes);
            ReportSyncFileProgress(context, progress, progressStage, stageFileCount, relativePath);
            await YieldAfterLargeBatchAsync(
                    context.Options,
                    progress.FilesCompleted,
                    fileCount,
                    context.CancellationToken)
                .ConfigureAwait(false);
        }

        private Task ReconcileChangeAsync(SyncRunContext context, SyncDeletePlan deletePlan, string pathKey)
        {
            context.LocalFilesByPath.TryGetValue(pathKey, out LocalFileSnapshot? local);
            context.RemoteFilesByPath.TryGetValue(pathKey, out RemoteFileSnapshot? remote);
            context.FileStateByPath.TryGetValue(pathKey, out SyncStateEntry? state);
            string relativePath = local?.RelativePath ?? remote?.RelativePath ?? state?.RelativePath ?? pathKey;
            return state is null
                ? fileReconciler.ReconcileWithoutBaselineAsync(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    relativePath,
                    local,
                    remote,
                    deletePlan.MissingPlaceholderHashes,
                    context.CancellationToken)
                : fileReconciler.ReconcileWithBaselineAsync(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    deletePlan.DeleteGuard,
                    deletePlan.ScopedFileDeleteKeys,
                    deletePlan.ScopedLocalDeletedFileKeys,
                    state,
                    relativePath,
                    local,
                    remote,
                    context.CancellationToken);
        }

        private static void ReportSyncFileProgress(
            SyncRunContext context,
            SyncFileReconciliationProgress progress,
            SyncRunProgressStage stage,
            int fileCount,
            string relativePath)
        {
            DateTime? lastReportedAtUtc = progress.GetLastReportedAtUtc(stage);
            ReportItemRunProgress(
                context.Options,
                stage,
                progress.GetFilesCompleted(stage),
                fileCount,
                relativePath,
                context.StartedAtUtc,
                ref lastReportedAtUtc,
                bytesCompleted: progress.CompletedTransferBytes,
                bytesTotal: progress.PlannedTransferBytesTotal);
            progress.SetLastReportedAtUtc(stage, lastReportedAtUtc);
        }

        private static IReadOnlyDictionary<SyncRunProgressStage, int> CountFileRunProgressStages(
            SyncRunContext context,
            IReadOnlyList<string> pathKeys)
        {
            Dictionary<SyncRunProgressStage, int> fileCountsByStage = [];
            foreach (string pathKey in pathKeys)
            {
                context.LocalFilesByPath.TryGetValue(pathKey, out LocalFileSnapshot? local);
                context.RemoteFilesByPath.TryGetValue(pathKey, out RemoteFileSnapshot? remote);
                context.FileStateByPath.TryGetValue(pathKey, out SyncStateEntry? state);
                SyncRunProgressStage stage = ResolveFileRunProgressStage(context.SyncPair, local, remote, state);
                fileCountsByStage[stage] = fileCountsByStage.GetValueOrDefault(stage) + 1;
            }

            return fileCountsByStage;
        }

        private static SyncRunProgressStage ResolveFileRunProgressStage(
            SyncPair syncPair,
            LocalFileSnapshot? local,
            RemoteFileSnapshot? remote,
            SyncStateEntry? state)
        {
            if (syncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles
                || local is not null
                || remote is null)
            {
                return SyncRunProgressStage.ReconcilingFiles;
            }

            if (state is null
                || (IsOnlineOnlyPlaceholderBaseline(syncPair, state)
                    && !RemoteMatchesBaseline(remote.File, state)))
            {
                return SyncRunProgressStage.CreatingPlaceholders;
            }

            return SyncRunProgressStage.ReconcilingFiles;
        }
    }
}
