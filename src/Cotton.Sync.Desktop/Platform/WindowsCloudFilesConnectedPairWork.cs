// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesConnectedPairWork(
        ISyncPairWork inner,
        WindowsCloudFilesSyncRootConnectionCoordinator connections) : ISyncPairWork
    {
        public Task RunOnceAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
        {
            return RunOnceAsync(syncPair, SyncRunRequest.Full, cancellationToken);
        }

        public async Task RunOnceAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken = default)
        {
            await connections.EnsureConnectedAsync(syncPair, cancellationToken).ConfigureAwait(false);
            await inner.RunOnceAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
        }
    }
}
