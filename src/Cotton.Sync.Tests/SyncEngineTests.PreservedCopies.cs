// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_FullCheckRemovesExpiredLocalCopies()
        {
            string expired = PreservedLocalCopies.CreateRootPath(
                _root, DateTime.UtcNow - PreservedLocalCopies.RetentionPeriod - TimeSpan.FromDays(1));
            string recent = PreservedLocalCopies.CreateRootPath(_root, DateTime.UtcNow);
            Directory.CreateDirectory(expired);
            Directory.CreateDirectory(recent);
            SyncEngine engine = new(
                new FakeLocalFileScanner(),
                new DescendantPathRemoteTreeCrawler(RemoteTree()),
                new FakeRemoteFileSynchronizer(),
                new SqliteSyncStateStore(_databasePath));

            await engine.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(expired), Is.False);
                Assert.That(Directory.Exists(recent), Is.True);
            });
        }
    }
}
