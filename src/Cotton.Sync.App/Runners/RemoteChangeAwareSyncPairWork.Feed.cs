// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Remote;

namespace Cotton.Sync.App.Runners
{
    public partial class RemoteChangeAwareSyncPairWork
    {
        private const int MaximumAccumulatedRemoteChanges = 1_000;

        private async Task<RemoteChangeFeedReadResult> ReadRemoteChangesAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            string syncPairId = syncPair.Id.ToString("D");
            RemoteChangeFeedBatch batch = await _remoteChanges
                .ReadAsync(syncPairId, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (batch.Changes.Count > MaximumAccumulatedRemoteChanges)
            {
                throw new InvalidOperationException(
                    "Remote change feed returned more changes than the maximum accumulation limit.");
            }

            List<SyncChangeDto> changes = new List<SyncChangeDto>(batch.Changes);

            while (ShouldReadNextPage(batch) && changes.Count < MaximumAccumulatedRemoteChanges)
            {
                int remainingCapacity = MaximumAccumulatedRemoteChanges - changes.Count;
                int pageSize = Math.Min(RemoteChangeFeedDefaults.PageSize, remainingCapacity);
                batch = await _remoteChanges
                    .ReadFromCursorAsync(
                        syncPairId,
                        batch.NextCursor,
                        pageSize,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (batch.Changes.Count > remainingCapacity)
                {
                    throw new InvalidOperationException(
                        "Remote change feed returned more changes than the requested page limit.");
                }

                changes.AddRange(batch.Changes);
            }

            bool cursorExpired = batch.CursorExpired;
            if (cursorExpired
                || (batch.HasMore && ReconcilesWholeVirtualTree(syncPair, request)))
            {
                batch = await ReadFeedEndAsync(syncPairId, batch, cancellationToken).ConfigureAwait(false);
                return new RemoteChangeFeedReadResult(batch, RemoteChangeFeedSnapshot.Empty, cursorExpired);
            }

            return new RemoteChangeFeedReadResult(
                batch,
                RemoteChangeFeedSnapshot.FromChanges(changes),
                CursorExpired: false);
        }

        private async Task<RemoteChangeFeedBatch> ReadFeedEndAsync(
            string syncPairId,
            RemoteChangeFeedBatch batch,
            CancellationToken cancellationToken)
        {
            while (batch.CursorExpired || ShouldReadNextPage(batch))
            {
                long cursor = batch.CursorExpired
                    ? batch.EarliestAvailableCursor ?? batch.SinceCursor
                    : batch.NextCursor;
                if (cursor <= batch.SinceCursor)
                {
                    return batch;
                }

                batch = await _remoteChanges
                    .ReadFromCursorAsync(
                        syncPairId,
                        cursor,
                        MaximumAccumulatedRemoteChanges,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return batch;
        }

        private static bool ReconcilesWholeVirtualTree(SyncPairSettings syncPair, SyncRunRequest request)
        {
            return syncPair.Mode == SyncPairMode.WindowsVirtualFiles
                && request.IsFull
                && !RemoteChangeScopedSyncPlanner.CanScopeFullRequest(request.Causes);
        }

        private static bool ShouldReadNextPage(RemoteChangeFeedBatch batch)
        {
            if (!batch.HasMore || batch.CursorExpired)
            {
                return false;
            }

            if (batch.NextCursor <= batch.SinceCursor)
            {
                throw new InvalidOperationException("Remote change feed reported more pages without advancing the cursor.");
            }

            return true;
        }

        private record RemoteChangeFeedReadResult(
            RemoteChangeFeedBatch Batch,
            RemoteChangeFeedSnapshot Snapshot,
            bool CursorExpired)
        {
            public bool HasObservedChanges => !Snapshot.IsEmpty;
        }
    }
}
