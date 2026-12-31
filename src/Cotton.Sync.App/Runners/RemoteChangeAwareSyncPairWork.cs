// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.App.Runners
{
    /// <summary>
    /// Wraps sync pair work with durable remote change-feed checkpoint handling.
    /// </summary>
    public partial class RemoteChangeAwareSyncPairWork(
        ISyncPairWork inner,
        IRemoteChangeFeedReader remoteChanges,
        ISyncStateStore? stateStore = null) : ISyncPairWork
    {
        private readonly ISyncPairWork _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        private readonly IRemoteChangeFeedReader _remoteChanges = remoteChanges ?? throw new ArgumentNullException(nameof(remoteChanges));
        private readonly RemoteChangeScopedSyncPlanner? _scopedSyncPlanner = stateStore is null ? null : new RemoteChangeScopedSyncPlanner(stateStore);
        private readonly ISyncStateStore? _stateStore = stateStore;

        /// <inheritdoc />
        public async Task RunOnceAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
        {
            await RunOnceAsync(syncPair, SyncRunRequest.Full, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task RunOnceAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            ArgumentNullException.ThrowIfNull(request);
            if (syncPair.Mode == SyncPairMode.WindowsVirtualFiles && !Directory.Exists(syncPair.LocalRootPath))
            {
                if (_stateStore is not null)
                {
                    await _stateStore.RequireFullReconcileAsync(syncPair.Id.ToString("D"), cancellationToken)
                        .ConfigureAwait(false);
                }

                throw new DirectoryNotFoundException($"Local sync root was not found: {syncPair.LocalRootPath}");
            }

            if (request.MissingOnlineOnlyPaths.Count != 0)
            {
                await _inner.RunOnceAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
                return;
            }

            SyncRunRequest nextRequest = request;
            while (await RunRemoteAwarePassAsync(syncPair, nextRequest, cancellationToken).ConfigureAwait(false))
            {
                nextRequest = SyncRunRequest.ForFull(SyncRunCause.RealtimeRemoteChange);
            }
        }

        private async Task<bool> RunRemoteAwarePassAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            SyncRunRequest effectiveRequest = await AddPendingFullReconcileCauseAsync(
                    syncPair,
                    request,
                    cancellationToken)
                .ConfigureAwait(false);

            effectiveRequest = await AddPendingMetadataPathsAsync(syncPair, effectiveRequest, cancellationToken)
                .ConfigureAwait(false);
            RemoteChangeFeedReadResult remoteRead = await ReadRemoteChangesAsync(
                    syncPair,
                    effectiveRequest,
                    cancellationToken)
                .ConfigureAwait(false);
            RemoteChangeFeedBatch remoteBatch = remoteRead.Batch;
            List<SyncFileMetadataPendingException> metadataFailures = [];

            if (remoteRead.CursorExpired)
            {
                await RunInnerAsync(
                        syncPair,
                        effectiveRequest.Merge(SyncRunRequest.ForFull(SyncRunCause.RemoteCursorExpired)),
                        RemoteChangeFeedSnapshot.Empty,
                        metadataFailures,
                        cancellationToken)
                    .ConfigureAwait(false);
                await _remoteChanges.AcknowledgeFullResyncAsync(remoteBatch, cancellationToken).ConfigureAwait(false);
                ThrowPendingMetadataFailure(metadataFailures);
                return false;
            }

            InnerRequestPlan innerPlan = await ExecuteInnerPlanAsync(
                    syncPair,
                    effectiveRequest,
                    remoteRead,
                    metadataFailures,
                    cancellationToken)
                .ConfigureAwait(false);

            bool acknowledged = ShouldAcknowledgeRemoteBatch(
                syncPair,
                remoteRead,
                innerPlan.RemoteChangesCovered,
                innerPlan.Request?.IsFull == true);
            if (acknowledged)
            {
                await _remoteChanges.AcknowledgeAsync(remoteBatch, cancellationToken).ConfigureAwait(false);
            }

            ThrowPendingMetadataFailure(metadataFailures);
            return acknowledged
                && syncPair.Mode == SyncPairMode.WindowsVirtualFiles
                && remoteBatch.HasMore;
        }

        private async Task<InnerRequestPlan> ExecuteInnerPlanAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            RemoteChangeFeedReadResult remoteRead,
            List<SyncFileMetadataPendingException> metadataFailures,
            CancellationToken cancellationToken)
        {
            if (CanSkipInnerSync(syncPair, request, remoteRead))
            {
                return new InnerRequestPlan(null, RemoteChangesCovered: true);
            }

            InnerRequestPlan innerPlan = await CreateInnerRequestAsync(
                    syncPair,
                    request,
                    remoteRead,
                    cancellationToken)
                .ConfigureAwait(false);
            if (innerPlan.Request is not null)
            {
                await RunInnerAsync(syncPair, innerPlan.Request, remoteRead.Snapshot, metadataFailures, cancellationToken).ConfigureAwait(false);
            }

            if (innerPlan.RemoteChangesCovered)
            {
                return innerPlan;
            }

            if (innerPlan.Request is null)
            {
                throw CreateUnresolvedRemotePathException();
            }

            SyncRunRequest? replayRequest = await CreateRemoteReplayRequestAsync(
                    syncPair,
                    request,
                    remoteRead,
                    cancellationToken)
                .ConfigureAwait(false);
            if (replayRequest is not null)
            {
                await RunInnerAsync(syncPair, replayRequest, remoteRead.Snapshot, metadataFailures, cancellationToken).ConfigureAwait(false);
            }

            return new InnerRequestPlan(replayRequest, RemoteChangesCovered: true);
        }

        private async Task<SyncRunRequest> AddPendingFullReconcileCauseAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles
                || !request.IsFull
                || _stateStore is null)
            {
                return request;
            }

            SyncChangeCursor cursor = await _stateStore
                .GetChangeCursorAsync(syncPair.Id.ToString("D"), cancellationToken)
                .ConfigureAwait(false);
            return cursor.HasCompletedFullReconcile
                ? request
                : request.Merge(SyncRunRequest.ForFull(SyncRunCause.InitialPopulation));
        }

        private async Task RunInnerAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            RemoteChangeFeedSnapshot remoteChanges,
            List<SyncFileMetadataPendingException> metadataFailures,
            CancellationToken cancellationToken)
        {
            try
            {
                await _inner.RunOnceAsync(syncPair, request.WithRemoteChanges(remoteChanges), cancellationToken).ConfigureAwait(false);
            }
            catch (SyncFileMetadataPendingException exception)
                when (syncPair.Mode == SyncPairMode.WindowsVirtualFiles && _stateStore is not null)
            {
                System.Diagnostics.Trace.TraceWarning(
                    "Content reconciliation completed with pending Cloud Files metadata: {0}", exception);
                metadataFailures.Add(exception);
            }

            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles
                || !request.IsFull
                || _stateStore is null)
            {
                return;
            }

            string syncPairId = syncPair.Id.ToString("D");
            SyncChangeCursor cursor = await _stateStore
                .GetChangeCursorAsync(syncPairId, cancellationToken)
                .ConfigureAwait(false);
            if (cursor.HasCompletedFullReconcile)
            {
                return;
            }

            cursor.HasCompletedFullReconcile = true;
            cursor.UpdatedAtUtc = DateTime.UtcNow;
            await _stateStore.SaveChangeCursorAsync(cursor, cancellationToken).ConfigureAwait(false);
        }

        private static bool CanSkipInnerSync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            RemoteChangeFeedReadResult remoteRead)
        {
            return syncPair.Mode == SyncPairMode.WindowsVirtualFiles
                && request.IsFull
                && request.LocalChangedPaths.Count == 0
                && RemoteChangeScopedSyncPlanner.CanSkipFullRequestWithoutMappedRemoteChanges(request.Causes)
                && remoteRead.Batch.SinceCursor > 0
                && !remoteRead.Batch.CursorExpired
                && !remoteRead.Batch.HasMore
                && !remoteRead.HasObservedChanges;
        }

        private async Task<InnerRequestPlan> CreateInnerRequestAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            RemoteChangeFeedReadResult remoteRead,
            CancellationToken cancellationToken)
        {
            if (remoteRead.Batch.CursorExpired
                || remoteRead.Batch.SinceCursor == 0)
            {
                return new InnerRequestPlan(request, RemoteChangesCovered: true);
            }

            if (remoteRead.Batch.HasMore && syncPair.Mode != SyncPairMode.WindowsVirtualFiles)
            {
                return new InnerRequestPlan(
                    request.Merge(SyncRunRequest.ForFull(request.Causes)),
                    RemoteChangesCovered: true);
            }

            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles)
            {
                return new InnerRequestPlan(request, RemoteChangesCovered: true);
            }

            if (!remoteRead.HasObservedChanges)
            {
                SyncRunRequest? localPlan = RemoteChangeScopedSyncPlanner.CreatePlanWithoutMappedRemoteChanges(
                    request,
                    hasUnresolvedChanges: false);
                return new InnerRequestPlan(localPlan, RemoteChangesCovered: true);
            }

            if (RequiresFullReconcileForWindowsVirtualFiles(request))
            {
                return new InnerRequestPlan(request, RemoteChangesCovered: true);
            }

            if (_scopedSyncPlanner is null)
            {
                throw new SyncActionRequiredException(
                    "Remote changes are pending, but scoped VFS planning is unavailable.");
            }

            RemoteChangeScopedSyncPlan scopedPlan = await _scopedSyncPlanner
                .CreatePlanAsync(syncPair, request, remoteRead.Snapshot, cancellationToken)
                .ConfigureAwait(false);
            if (ReconcilesWholeVirtualTree(syncPair, request))
            {
                return new InnerRequestPlan(scopedPlan.Request ?? request, RemoteChangesCovered: true);
            }

            return new InnerRequestPlan(scopedPlan.Request, !scopedPlan.HasUnresolvedChanges);
        }

        private async Task<SyncRunRequest?> CreateRemoteReplayRequestAsync(
            SyncPairSettings syncPair,
            SyncRunRequest originalRequest,
            RemoteChangeFeedReadResult remoteRead,
            CancellationToken cancellationToken)
        {
            if (_scopedSyncPlanner is null)
            {
                throw new SyncActionRequiredException(
                    "Remote changes are pending, but scoped recovery is unavailable. Refresh the sync folder to rebuild its state.");
            }

            RemoteChangeScopedSyncPlan replayPlan = await _scopedSyncPlanner
                .CreatePlanAsync(
                    syncPair,
                    SyncRunRequest.ForFull(originalRequest.Causes),
                    remoteRead.Snapshot,
                    cancellationToken)
                .ConfigureAwait(false);
            if (replayPlan.HasUnresolvedChanges)
            {
                throw CreateUnresolvedRemotePathException();
            }

            return replayPlan.Request;
        }

        private static SyncActionRequiredException CreateUnresolvedRemotePathException()
        {
            return new SyncActionRequiredException(
                "Remote changes inside this sync folder could not be mapped to local paths. "
                + "Refresh the sync folder to rebuild its state.");
        }

        private static bool RequiresFullReconcileForWindowsVirtualFiles(SyncRunRequest request)
        {
            return request.IsFull
                && (request.Causes & SyncRunCause.InitialPopulation) != SyncRunCause.None;
        }

        private static bool ShouldAcknowledgeRemoteBatch(
            SyncPairSettings syncPair,
            RemoteChangeFeedReadResult remoteRead,
            bool remoteChangesCovered,
            bool performedFullSync)
        {
            if (!remoteChangesCovered)
            {
                return false;
            }

            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles
                || remoteRead.HasObservedChanges
                || performedFullSync)
            {
                return true;
            }

            // An empty VFS feed page can be a high-water snapshot before another client's mutation is visible.
            // Keep the cursor pinned unless a full sync actually reconciled the tree.
            return false;
        }

        private record InnerRequestPlan(SyncRunRequest? Request, bool RemoteChangesCovered);
    }
}
