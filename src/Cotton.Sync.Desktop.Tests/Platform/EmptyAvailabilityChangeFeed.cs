// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Remote;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    internal class EmptyAvailabilityChangeFeed : IRemoteChangeFeedReader
    {
        public int Reads { get; private set; }

        public Task<RemoteChangeFeedBatch> ReadAsync(
            string syncPairId, int limit = RemoteChangeFeedDefaults.PageSize, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(new RemoteChangeFeedBatch(syncPairId, 1, 1, false, false, null, []));
        }

        public Task<RemoteChangeFeedBatch> ReadFromCursorAsync(
            string syncPairId, long sinceCursor, int limit = RemoteChangeFeedDefaults.PageSize, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task AcknowledgeAsync(RemoteChangeFeedBatch batch, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task AcknowledgeFullResyncAsync(RemoteChangeFeedBatch batch, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}
