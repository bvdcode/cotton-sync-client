// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.App.Tests.LocalChanges
{
    public partial class LocalChangeSyncCoordinatorTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public async Task ProviderWriteBurst_KeepsBothSidesOfAnOnlineOnlyFileMove(bool burstIsActive)
        {
            SyncPairSettings syncPair = CreatePair(isEnabled: true, SyncPairMode.WindowsVirtualFiles);
            FakeWatcherFactory watcherFactory = new();
            FakeSyncSupervisor supervisor = new();
            LocalChangeSuppression suppression = new(
                path => path.EndsWith("new.bin", StringComparison.OrdinalIgnoreCase));
            IDisposable burst = suppression.SuppressProviderWriteBurst(syncPair.Id, syncPair.LocalRootPath);
            if (!burstIsActive)
            {
                burst.Dispose();
            }

            LocalChangeSyncCoordinator coordinator = new(
                new FakeSyncPairSettingsStore([syncPair]),
                supervisor,
                watcherFactory,
                DebounceInterval,
                changeSuppression: suppression);
            await coordinator.StartAsync();

            watcherFactory.CreatedWatchers[syncPair.Id].Raise(
                FullPath(syncPair, "Old/old.bin"), LocalSyncRootChangeKind.Deleted);
            watcherFactory.CreatedWatchers[syncPair.Id].Raise(
                FullPath(syncPair, "New/new.bin"), LocalSyncRootChangeKind.Created);

            bool observed = await supervisor.WaitForSyncAsync(TestTimeouts.Completion);
            await coordinator.StopAsync();
            burst.Dispose();

            Assert.Multiple(() =>
            {
                Assert.That(observed, Is.True);
                Assert.That(
                    supervisor.LastRequest?.LocalChangedPaths,
                    Is.EquivalentTo(new[] { "Old/old.bin", "New/new.bin" }));
                Assert.That(supervisor.LastRequest?.LocalDeletedPaths, Is.EqualTo(new[] { "Old/old.bin" }));
            });
        }
    }
}
