// SPDX-License-Identifier: MIT
// Copyright (c) 2025-2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.State
{
    /// <summary>
    /// Provides sync state recovery operations.
    /// </summary>
    public static class SyncStateStoreRecoveryExtensions
    {
        /// <summary>
        /// Requires a full reconcile before local absence can be treated as a deletion again.
        /// </summary>
        public static async Task RequireFullReconcileAsync(
            this ISyncStateStore stateStore,
            string syncPairId,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(stateStore);
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            SyncChangeCursor cursor = await stateStore
                .GetChangeCursorAsync(syncPairId, cancellationToken)
                .ConfigureAwait(false);
            cursor.HasCompletedFullReconcile = false;
            cursor.UpdatedAtUtc = DateTime.UtcNow;
            await stateStore.SaveChangeCursorAsync(cursor, cancellationToken).ConfigureAwait(false);
        }
    }
}
