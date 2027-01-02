// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Activities;
using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Collections.Concurrent;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsVirtualFilesUploadFinalizationPairWork(
        ISyncPairWork inner,
        IAppActivityPublisher activityPublisher,
        ISyncStateStore stateStore,
        IWindowsCloudFilesAdapter cloudFiles,
        ILocalChangeSuppression? localChangeSuppression = null,
        IAppRunProgressPublisher? runProgressPublisher = null) : ISyncPairWork
    {
        private const int StateBatchSize = 16;
        private readonly ISyncPairWork _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        private readonly IAppActivityPublisher _activityPublisher = activityPublisher ?? throw new ArgumentNullException(nameof(activityPublisher));
        private readonly ISyncStateStore _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        private readonly IWindowsCloudFilesAdapter _cloudFiles = cloudFiles ?? throw new ArgumentNullException(nameof(cloudFiles));
        private readonly ILocalChangeSuppression? _localChangeSuppression = localChangeSuppression;
        private readonly IAppRunProgressPublisher? _runProgressPublisher = runProgressPublisher;

        public async Task RunOnceAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
        {
            await RunOnceAsync(syncPair, SyncRunRequest.Full, cancellationToken).ConfigureAwait(false);
        }

        public async Task RunOnceAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            ArgumentNullException.ThrowIfNull(request);
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles || request.MissingOnlineOnlyPaths.Count != 0)
            {
                await _inner.RunOnceAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
                return;
            }

            await RunAndFinalizeUploadsAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
        }

        private async Task RunAndFinalizeUploadsAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            ConcurrentDictionary<string, SyncActivityKind> activities = new(StringComparer.OrdinalIgnoreCase);
            Exception? syncFailure = null;
            using (_activityPublisher.Subscribe(new DesktopObserver<AppSyncActivity>(CollectActivity)))
            {
                try
                {
                    await _inner.RunOnceAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is SyncActionRequiredException or LocalFilesPendingException)
                {
                    System.Diagnostics.Trace.TraceWarning(
                        "Finishing completed Cloud Files transfers after a partial sync failure: {0}", exception);
                    syncFailure = exception;
                }
            }

            void CollectActivity(AppSyncActivity activity)
            {
                if (activity.SyncPairId != syncPair.Id
                    || activity.Type is not (SyncActivityKind.Uploaded or SyncActivityKind.Converged
                        or SyncActivityKind.Downloaded or SyncActivityKind.Conflict)
                    || string.IsNullOrWhiteSpace(activity.ItemPath))
                {
                    return;
                }

                try
                {
                    activities[SyncPath.Normalize(activity.ItemPath)] = activity.Type;
                }
                catch (ArgumentException exception)
                {
                    System.Diagnostics.Trace.TraceWarning("Ignoring an invalid Cloud Files activity path: {0}", exception.Message);
                }
            }

            HashSet<string> finalizedPaths = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> pendingPaths = new(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<string> finalizationPaths = await GetFinalizationPathsAsync(syncPair, activities.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            if (syncFailure is LocalFilesPendingException { InnerException: LocalFolderMovedException } interrupted)
            {
                (finalizationPaths, syncFailure) = await PostponeFoldersAsync(
                    syncPair, finalizationPaths, interrupted, cancellationToken).ConfigureAwait(false);
            }

            if (finalizationPaths.Count == 0)
            {
                if (syncFailure is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(syncFailure).Throw();
                }

                return;
            }

            DateTime startedAtUtc = DateTime.UtcNow;
            int finalizedCount = 0;
            int totalCount = CountFinalizationItems(finalizationPaths);
            PublishFinalizationProgress(syncPair.Id, request, startedAtUtc, finalizedCount, totalCount, isCompleted: false);
            void RecordFinalizedPath()
            {
                finalizedCount++;
                PublishFinalizationProgress(
                    syncPair.Id, request, startedAtUtc, finalizedCount, totalCount, isCompleted: false);
            }

            try
            {
                (List<string> failures, List<string> busyPaths, bool canResumeFromState) = await FinalizePathsAsync(
                    syncPair, finalizationPaths, finalizedPaths, pendingPaths, RecordFinalizedPath, cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfFinalizationFailed(failures, canResumeFromState, IncludeBusyPaths(syncFailure, busyPaths));

                foreach (string relativePath in finalizationPaths)
                {
                    await FinalizeAncestorDirectoriesAsync(
                            syncPair, relativePath, finalizedPaths, pendingPaths, RecordFinalizedPath, cancellationToken)
                        .ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (busyPaths.Count > 0)
                {
                    throw CreatePendingFailure(busyPaths);
                }

                if (pendingPaths.Count == 0)
                {
                    _cloudFiles.SetSyncRootInSyncState(syncPair);
                    finalizedCount++;
                }
            }
            finally
            {
                PublishFinalizationProgress(
                    syncPair.Id,
                    request,
                    startedAtUtc,
                    finalizedCount,
                    totalCount,
                    isCompleted: true);
            }
        }

        private async Task<(List<string> Failures, List<string> BusyPaths, bool CanResumeFromState)> FinalizePathsAsync(
            SyncPairSettings syncPair, IReadOnlyList<string> finalizationPaths, ISet<string> finalizedPaths,
            HashSet<string> pendingPaths,
            Action recordFinalizedPath, CancellationToken cancellationToken)
        {
            List<string> failures = [];
            List<string> busyPaths = [];
            List<SyncStateEntry> finalizedStates = [];
            bool canResumeFromState = true;
            try
            {
                foreach (string relativePath in finalizationPaths)
                {
                    try
                    {
                        if (!pendingPaths.Contains(relativePath)
                            && await TryFinalizePathAsync(syncPair, relativePath, pendingPaths, finalizedStates, cancellationToken)
                                .ConfigureAwait(false))
                        {
                            finalizedPaths.Add(relativePath);
                            recordFinalizedPath();
                        }
                    }
                    catch (WindowsCloudFilesNativeException exception)
                        when (WindowsCloudFilesNativeOperationExecutor.IsFileSystemLimitation(exception))
                    {
                        System.Diagnostics.Trace.TraceError(
                            "Cloud Files metadata could not be finalized for {0}: {1}", relativePath, exception);
                        failures.Add(relativePath);
                        SyncStateEntry? failedState = await _stateStore
                            .GetAsync(syncPair.Id.ToString("D"), relativePath, cancellationToken)
                            .ConfigureAwait(false);
                        canResumeFromState &= failedState?.NeedsPlaceholderConversion == true;
                    }
                    catch (LocalFileUnavailableException exception)
                    {
                        System.Diagnostics.Trace.TraceInformation(
                            "Postponing Cloud Files finalization for {0}: {1}", relativePath, exception.Message);
                        busyPaths.Add(relativePath);
                        AddPendingPath(pendingPaths, relativePath);
                    }

                    if (finalizedStates.Count >= StateBatchSize)
                    {
                        await SaveFinalizedStatesAsync(finalizedStates, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                await SaveFinalizedStatesAsync(finalizedStates, CancellationToken.None).ConfigureAwait(false);
            }

            return (failures, busyPaths, canResumeFromState);
        }

        private async Task SaveFinalizedStatesAsync(
            List<SyncStateEntry> finalizedStates,
            CancellationToken cancellationToken)
        {
            if (finalizedStates.Count > 0)
            {
                await _stateStore.UpsertManyAsync(finalizedStates, cancellationToken).ConfigureAwait(false);
                finalizedStates.Clear();
            }
        }

        private async Task<IReadOnlyList<string>> GetFinalizationPathsAsync(
            SyncPairSettings syncPair,
            KeyValuePair<string, SyncActivityKind>[] activities,
            CancellationToken cancellationToken)
        {
            List<string> paths = [];
            foreach ((string path, SyncActivityKind kind) in activities.OrderBy(activity => activity.Key, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (kind == SyncActivityKind.Conflict)
                {
                    SyncStateEntry? state = await _stateStore
                        .GetAsync(syncPair.Id.ToString("D"), path, cancellationToken)
                        .ConfigureAwait(false);
                    if (state is not { Kind: SyncEntryKind.File }
                        || string.IsNullOrWhiteSpace(state.LocalContentHash)
                        || !string.Equals(state.LocalContentHash, state.RemoteContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                paths.Add(path);
            }

            return paths;
        }

        private async ValueTask<bool> TryFinalizePathAsync(
            SyncPairSettings syncPair,
            string relativePath,
            HashSet<string> pendingPaths,
            List<SyncStateEntry>? finalizedStates,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SuppressMetadataWrite(syncPair, relativePath);
            SyncStateEntry? state = await _stateStore
                .GetAsync(syncPair.Id.ToString("D"), relativePath, cancellationToken)
                .ConfigureAwait(false);
            try
            {
                if (finalizedStates is not null && state is { Kind: SyncEntryKind.File })
                {
                    await FinalizeFilePlaceholderAsync(syncPair, relativePath, state, cancellationToken).ConfigureAwait(false);
                    finalizedStates.Add(state);
                    return true;
                }

                if (state is { Kind: SyncEntryKind.Directory, RemoteNodeId: not null })
                {
                    bool complete = await _cloudFiles.FinalizeTrackedDirectoryAsync(
                        WindowsCloudFilesDirectoryRequestFactory.Create(syncPair, state, relativePath),
                        _stateStore, cancellationToken).ConfigureAwait(false);
                    if (complete)
                    {
                        return true;
                    }
                }
                else
                {
                    if (finalizedStates is not null && state is null)
                    {
                        System.Diagnostics.Trace.TraceInformation(
                            "Skipping Cloud Files finalization for a path that is no longer tracked: {0}", relativePath);
                        AddPendingPath(pendingPaths, relativePath);
                        return false;
                    }

                    _cloudFiles.SetInSyncState(syncPair, relativePath);
                    return true;
                }
            }
            catch (Exception exception) when (WindowsCloudFilesNativeException.IndicatesMissingPath(exception))
            {
                System.Diagnostics.Trace.TraceInformation(
                    "Skipping Cloud Files finalization for a path that disappeared during sync: {0} ({1})",
                    relativePath, exception.Message);
            }

            AddPendingPath(pendingPaths, relativePath);
            return false;
        }

        private static void AddPendingPath(HashSet<string> pendingPaths, string relativePath)
        {
            pendingPaths.Add(relativePath);
            pendingPaths.UnionWith(CreateAncestorDirectoryPaths(relativePath));
        }

        private async Task FinalizeFilePlaceholderAsync(
            SyncPairSettings syncPair,
            string relativePath,
            SyncStateEntry state,
            CancellationToken cancellationToken)
        {
            RemoteFilePlaceholderResult placeholder = await _cloudFiles.FinalizeUploadedFilePlaceholderAsync(
                syncPair, state, cancellationToken).ConfigureAwait(false);
            if (placeholder.PlaceholderIdentity is not { Length: > 0 })
            {
                throw new InvalidOperationException(
                    "Uploaded Cloud Files finalization did not return placeholder identity for "
                    + relativePath
                    + ".");
            }

            state.PlaceholderIdentity = placeholder.PlaceholderIdentity;
            state.PlaceholderHydrationState = placeholder.HydrationState;
            state.LocalSizeBytes = placeholder.LocalSizeBytes ?? state.LocalSizeBytes;
            state.LocalLastWriteUtc = placeholder.LocalLastWriteUtc?.ToUniversalTime() ?? state.LocalLastWriteUtc;
            state.SyncedAtUtc = DateTime.UtcNow;
        }

        private async Task FinalizeAncestorDirectoriesAsync(
            SyncPairSettings syncPair,
            string relativePath,
            HashSet<string> finalizedPaths,
            HashSet<string> pendingPaths,
            Action recordFinalizedPath,
            CancellationToken cancellationToken)
        {
            foreach (string directoryPath in CreateAncestorDirectoryPaths(relativePath).Reverse())
            {
                if (!pendingPaths.Contains(directoryPath) && !finalizedPaths.Contains(directoryPath)
                    && await TryFinalizePathAsync(syncPair, directoryPath, pendingPaths, finalizedStates: null, cancellationToken)
                        .ConfigureAwait(false))
                {
                    finalizedPaths.Add(directoryPath);
                    recordFinalizedPath();
                }
            }
        }

        private void SuppressMetadataWrite(SyncPairSettings syncPair, string relativePath)
        {
            _localChangeSuppression?.SuppressProviderMetadataWrite(
                syncPair.Id,
                syncPair.LocalRootPath,
                relativePath);
        }

        private void PublishFinalizationProgress(
            Guid syncPairId,
            SyncRunRequest request,
            DateTime startedAtUtc,
            int finalizedCount,
            int totalCount,
            bool isCompleted)
        {
            _runProgressPublisher?.Publish(new AppRunProgress(
                syncPairId,
                SyncRunProgressStage.FinalizingCloudFiles,
                finalizedCount,
                totalCount,
                string.Empty,
                startedAtUtc,
                isCompleted,
                DateTime.UtcNow,
                causes: request.Causes,
                isFull: request.IsFull,
                requestedPathCount: request.IsFull ? 0 : request.LocalChangedPaths.Count));
        }

        private static int CountFinalizationItems(IReadOnlyList<string> paths)
        {
            HashSet<string> finalizationPaths = new(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                finalizationPaths.Add(path);
                foreach (string directoryPath in CreateAncestorDirectoryPaths(path))
                {
                    finalizationPaths.Add(directoryPath);
                }
            }

            return finalizationPaths.Count + 1;
        }

        private static IEnumerable<string> CreateAncestorDirectoryPaths(string relativePath)
        {
            string[] segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int length = 1; length < segments.Length; length++)
            {
                yield return string.Join("/", segments.Take(length));
            }
        }
    }
}
