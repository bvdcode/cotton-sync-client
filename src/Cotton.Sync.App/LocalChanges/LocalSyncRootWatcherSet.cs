// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;
using Microsoft.Extensions.Logging;

namespace Cotton.Sync.App.LocalChanges
{
    internal class LocalSyncRootWatcherSet(
        ILocalSyncRootWatcherFactory watcherFactory,
        EventHandler<LocalSyncRootChange> changed,
        ILogger logger)
    {
        private readonly List<ILocalSyncRootWatcher> _watchers = [];

        public async Task StartAsync(SyncPairSettings syncPair, CancellationToken cancellationToken)
        {
            ILocalSyncRootWatcher watcher = watcherFactory.Create(syncPair);
            watcher.Changed += changed;
            _watchers.Add(watcher);
            try
            {
                await watcher.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException exception)
            {
                logger.LogWarning(
                    exception,
                    "Skipped watching unavailable local folder {LocalRootPath} for {SyncPairId}.",
                    syncPair.LocalRootPath,
                    syncPair.Id);
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            foreach (ILocalSyncRootWatcher watcher in _watchers)
            {
                watcher.Changed -= changed;
                await watcher.StopAsync(cancellationToken).ConfigureAwait(false);
                await watcher.DisposeAsync().ConfigureAwait(false);
            }

            _watchers.Clear();
        }
    }
}
