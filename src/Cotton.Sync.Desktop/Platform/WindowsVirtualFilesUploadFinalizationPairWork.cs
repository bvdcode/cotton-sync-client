// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Activities;
using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsVirtualFilesUploadFinalizationPairWork : ISyncPairWork
    {
        private readonly ISyncPairWork _inner;
        private readonly IAppActivityPublisher _activityPublisher;
        private readonly ISyncStateStore _stateStore;
        private readonly IWindowsCloudFilesAdapter _cloudFiles;
        private readonly ILocalChangeSuppression? _localChangeSuppression;
        private readonly IAppRunProgressPublisher? _runProgressPublisher;

        public WindowsVirtualFilesUploadFinalizationPairWork(
            ISyncPairWork inner,
            IAppActivityPublisher activityPublisher,
            ISyncStateStore stateStore,
            IWindowsCloudFilesAdapter cloudFiles,
            ILocalChangeSuppression? localChangeSuppression = null,
            IAppRunProgressPublisher? runProgressPublisher = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _activityPublisher = activityPublisher ?? throw new ArgumentNullException(nameof(activityPublisher));
            _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
            _cloudFiles = cloudFiles ?? throw new ArgumentNullException(nameof(cloudFiles));
            _localChangeSuppression = localChangeSuppression;
            _runProgressPublisher = runProgressPublisher;
        }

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
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles)
            {
                await _inner.RunOnceAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
                return;
            }

            await RunAndFinalizeUploadsAsync(
                syncPair,
                request,
                () => _inner.RunOnceAsync(syncPair, request, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        private async Task RunAndFinalizeUploadsAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            Func<Task> runInnerAsync,
            CancellationToken cancellationToken)
        {
            CloudFilesFinalizationActivityCollector collector = new(syncPair.Id);
            using IDisposable subscription = _activityPublisher.Subscribe(collector);
            SyncActionRequiredException? syncFailure = null;
            try
            {
                await runInnerAsync().ConfigureAwait(false);
            }
            catch (SyncActionRequiredException exception)
            {
                System.Diagnostics.Trace.TraceWarning(
                    "Finishing completed Cloud Files transfers after a partial sync failure: {0}", exception);
                syncFailure = exception;
            }

            HashSet<string> finalizedPaths = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> missingPaths = new(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<string> finalizationPaths = await GetFinalizationPathsAsync(syncPair, collector, cancellationToken)
                .ConfigureAwait(false);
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
                (List<string> failures, bool canResumeFromState) = await FinalizePathsAsync(
                    syncPair, finalizationPaths, finalizedPaths, missingPaths, RecordFinalizedPath, cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfFinalizationFailed(failures, canResumeFromState, syncFailure);

                foreach (string relativePath in finalizationPaths)
                {
                    await FinalizeAncestorDirectoriesAsync(
                            syncPair, relativePath, finalizedPaths, missingPaths, RecordFinalizedPath, cancellationToken)
                        .ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (missingPaths.Count == 0)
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

        private static void ThrowIfFinalizationFailed(
            List<string> failures, bool canResumeFromState, SyncActionRequiredException? syncFailure)
        {
            if (failures.Count > 0)
            {
                string message = VirtualFileUserFacingCopy.CreateMetadataIncompleteMessage(failures);
                if (syncFailure is not null)
                {
                    message = syncFailure.Message + Environment.NewLine + Environment.NewLine + message;
                }

                if (syncFailure is null && canResumeFromState)
                {
                    throw new SyncFileMetadataPendingException(message);
                }

                throw new SyncActionRequiredException(message);
            }

            if (syncFailure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(syncFailure).Throw();
            }
        }

        private async Task<(List<string> Failures, bool CanResumeFromState)> FinalizePathsAsync(
            SyncPairSettings syncPair, IReadOnlyList<string> finalizationPaths, ISet<string> finalizedPaths,
            HashSet<string> missingPaths,
            Action recordFinalizedPath, CancellationToken cancellationToken)
        {
            List<string> failures = [];
            bool canResumeFromState = true;
            foreach (string relativePath in finalizationPaths)
            {
                try
                {
                    if (missingPaths.Contains(relativePath))
                    {
                        continue;
                    }
                    await FinalizeTrackedPathAsync(syncPair, relativePath, missingPaths, cancellationToken).ConfigureAwait(false);
                    finalizedPaths.Add(relativePath);
                    recordFinalizedPath();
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
            }

            return (failures, canResumeFromState);
        }

        private async Task<IReadOnlyList<string>> GetFinalizationPathsAsync(
            SyncPairSettings syncPair,
            CloudFilesFinalizationActivityCollector collector,
            CancellationToken cancellationToken)
        {
            List<string> paths = [];
            foreach ((string path, SyncActivityKind kind) in collector.GetActivities())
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

        private async Task FinalizeTrackedPathAsync(
            SyncPairSettings syncPair,
            string relativePath,
            HashSet<string> missingPaths,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SuppressMetadataWrite(syncPair, relativePath);
            SyncStateEntry? state = await _stateStore
                .GetAsync(syncPair.Id.ToString("D"), relativePath, cancellationToken)
                .ConfigureAwait(false);
            if (state is null)
            {
                throw CreateMissingFinalizationStateException(relativePath);
            }

            switch (state.Kind)
            {
                case SyncEntryKind.File:
                    await FinalizeFilePlaceholderAsync(syncPair, relativePath, state, missingPaths, cancellationToken)
                        .ConfigureAwait(false);
                    return;
                case SyncEntryKind.Directory:
                    await FinalizeDirectoryPlaceholderAsync(syncPair, relativePath, state, missingPaths, cancellationToken).ConfigureAwait(false);
                    return;
                default:
                    throw CreateMissingFinalizationStateException(relativePath);
            }
        }

        private async Task FinalizeFilePlaceholderAsync(
            SyncPairSettings syncPair,
            string relativePath,
            SyncStateEntry state,
            HashSet<string> missingPaths,
            CancellationToken cancellationToken)
        {
            RemoteFilePlaceholderResult placeholder;
            try
            {
                placeholder = await _cloudFiles.FinalizeUploadedFilePlaceholderAsync(syncPair, state, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (IsMissingPath(exception))
            {
                RecordMissingPath(missingPaths, relativePath, exception);
                return;
            }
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
            await _stateStore.UpsertAsync(state, cancellationToken).ConfigureAwait(false);
        }

        private async Task FinalizeAncestorDirectoriesAsync(
            SyncPairSettings syncPair,
            string relativePath,
            HashSet<string> finalizedPaths,
            HashSet<string> missingPaths,
            Action recordFinalizedPath,
            CancellationToken cancellationToken)
        {
            foreach (string directoryPath in CreateAncestorDirectoryPaths(relativePath).Reverse())
            {
                if (missingPaths.Contains(directoryPath) || !finalizedPaths.Add(directoryPath))
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                SuppressMetadataWrite(syncPair, directoryPath);
                SyncStateEntry? directoryState = await _stateStore
                    .GetAsync(syncPair.Id.ToString("D"), directoryPath, cancellationToken)
                    .ConfigureAwait(false);
                await FinalizeDirectoryPlaceholderAsync(syncPair, directoryPath, directoryState, missingPaths, cancellationToken)
                    .ConfigureAwait(false);
                recordFinalizedPath();
            }
        }

        private static bool IsMissingPath(Exception exception) =>
            exception is WindowsCloudFilesNativeException { IsMissingPath: true }
                or FileNotFoundException or DirectoryNotFoundException;

        private static void RecordMissingPath(HashSet<string> missingPaths, string path, Exception exception)
        {
            missingPaths.Add(path);
            missingPaths.UnionWith(CreateAncestorDirectoryPaths(path));
            System.Diagnostics.Trace.TraceInformation(
                "Skipping Cloud Files finalization for a path that disappeared during sync: {0} ({1})",
                path, exception.Message);
        }

        private void SuppressMetadataWrite(SyncPairSettings syncPair, string relativePath)
        {
            _localChangeSuppression?.SuppressProviderMetadataWrite(
                syncPair.Id,
                syncPair.LocalRootPath,
                relativePath);
        }

        private static InvalidOperationException CreateMissingFinalizationStateException(string relativePath)
        {
            return new InvalidOperationException(
                "Uploaded Cloud Files finalization requires synced file or directory state for "
                + relativePath
                + ".");
        }

        private async ValueTask FinalizeDirectoryPlaceholderAsync(
            SyncPairSettings syncPair,
            string relativePath,
            SyncStateEntry? directoryState,
            HashSet<string> missingPaths,
            CancellationToken cancellationToken)
        {
            try
            {
                if (directoryState is not { Kind: SyncEntryKind.Directory, RemoteNodeId: not null })
                {
                    _cloudFiles.SetInSyncState(syncPair, relativePath);
                    return;
                }

                await _cloudFiles.FinalizeTrackedDirectoryAsync(
                    WindowsCloudFilesDirectoryRequestFactory.Create(syncPair, directoryState, relativePath),
                    _stateStore, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsMissingPath(exception))
            {
                RecordMissingPath(missingPaths, relativePath, exception);
            }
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
