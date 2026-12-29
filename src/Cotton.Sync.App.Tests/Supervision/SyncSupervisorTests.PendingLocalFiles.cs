// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Status;
using Cotton.Sync.App.Supervision;
using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.App.Tests.Supervision
{
    public partial class SyncSupervisorTests
    {
        [Test]
        public async Task SyncNowAsync_RetriesPendingLocalFilesAndPublishesRecovery()
        {
            SyncPairSettings documents = CreatePair("Documents", isEnabled: true);
            FakeSyncPairRunnerFactory factory = new();
            InMemoryAppStatusPublisher publisher = new();
            SyncSupervisor supervisor = new(
                new FakeSyncPairSettingsStore([documents]),
                factory,
                publisher,
                pendingFilesRetryDelay: TimeSpan.FromMilliseconds(10));
            await supervisor.StartAsync();
            FakeSyncPairRunner runner = factory.CreatedRunners[documents.Id];
            runner.PendingPassesRemaining = 3;

            await supervisor.SyncNowAsync(documents.Id);

            Assert.That(
                () => publisher.Current.SyncPairs.Single().State,
                Is.EqualTo(SyncPairRunState.Idle).After(5000, 20));
            Assert.Multiple(() =>
            {
                Assert.That(runner.PendingPassesRemaining, Is.Zero);
                Assert.That(runner.SyncNowCallCount, Is.EqualTo(1));
            });
        }
    }
}
