// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Models.Enums;
using Cotton.Sync;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.App.Tests.Runners
{
    public partial class RemoteChangeAwareSyncPairWorkTests
    {
        [TestCase(SyncChangeKind.FileCreated)]
        [TestCase(SyncChangeKind.FileRenamed)]
        [TestCase(SyncChangeKind.FileRestored)]
        [TestCase(SyncChangeKind.FolderCreated)]
        [TestCase(SyncChangeKind.FolderRenamed)]
        [TestCase(SyncChangeKind.FolderRestored)]
        public async Task RunOnceAsync_WithTrackedItemChangedInUnknownParentChecksItsTrackedPath(SyncChangeKind kind)
        {
            SyncPairSettings pair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            Guid itemId = Guid.NewGuid();
            bool isFile = kind is SyncChangeKind.FileCreated or SyncChangeKind.FileRenamed or SyncChangeKind.FileRestored;
            FakeSyncStateStore state = new(new SyncStateEntry
            {
                SyncPairId = pair.Id.ToString("D"),
                RelativePath = "Current/item",
                Kind = isFile ? SyncEntryKind.File : SyncEntryKind.Directory,
                RemoteFileId = isFile ? itemId : null,
                RemoteNodeId = isFile ? null : itemId,
            });
            RemoteChangeFeedBatch batch = new(pair.Id.ToString("D"), 10, 11, false, false, 5,
            [
                new SyncChangeDto
                {
                    Id = 11,
                    Kind = kind,
                    LayoutId = Guid.NewGuid(),
                    ItemId = itemId,
                    ParentNodeId = Guid.NewGuid(),
                    Name = "item",
                    CreatedAt = DateTime.UtcNow,
                },
            ]);
            FakeSyncPairWork inner = new();
            FakeRemoteChangeFeedReader feed = new(batch);
            RemoteChangeAwareSyncPairWork work = new(inner, feed, state);

            await work.RunOnceAsync(pair, SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.Multiple(() =>
            {
                Assert.That(inner.RunCallCount, Is.EqualTo(1));
                Assert.That(inner.LastRequest?.IsFull, Is.False);
                Assert.That(inner.LastRequest?.LocalChangedPaths, Is.EqualTo(new[] { "Current/item" }));
                Assert.That(feed.AcknowledgedBatches, Is.EqualTo(new[] { batch }));
            });
        }

        [TestCase(false, SyncRunCause.Manual)]
        [TestCase(true, SyncRunCause.Manual | SyncRunCause.CheckNow)]
        public async Task RunOnceAsync_WholeTreePassStartsFromTheEndOfALongFeedHistory(
            bool completedBefore,
            SyncRunCause causes)
        {
            SyncPairSettings pair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            string pairId = pair.Id.ToString("D");
            RemoteChangeFeedBatch[] pages = Enumerable.Range(0, 4)
                .Select(page => new RemoteChangeFeedBatch(
                    pairId,
                    page * 500,
                    (page + 1) * 500,
                    page < 3,
                    false,
                    0,
                    CreateFileChanges((page * 500) + 1, 500, Guid.NewGuid())))
                .ToArray();
            FakeSyncStateStore state = new()
            {
                Cursor = new SyncChangeCursor { HasCompletedFullReconcile = completedBefore },
            };
            FakeSyncPairWork inner = new();
            FakeRemoteChangeFeedReader feed = new(pages);
            RemoteChangeAwareSyncPairWork work = new(inner, feed, state);

            await work.RunOnceAsync(pair, SyncRunRequest.ForFull(causes));

            Assert.Multiple(() =>
            {
                Assert.That(inner.RunCallCount, Is.EqualTo(1));
                Assert.That(inner.LastRequest?.IsFull, Is.True);
                Assert.That(inner.LastRequest?.RemoteChanges.IsEmpty, Is.True);
                Assert.That(feed.AcknowledgedBatches, Is.EqualTo(new[] { pages[3] }));
            });
        }

        [Test]
        public async Task RunOnceAsync_LongBacklogIsCaughtUpWithoutWaitingForTheNextCheck()
        {
            SyncPairSettings pair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            string pairId = pair.Id.ToString("D");
            RemoteChangeFeedBatch[] pages = Enumerable.Range(0, 5)
                .Select(page => new RemoteChangeFeedBatch(
                    pairId,
                    10 + (page * 500),
                    10 + ((page + 1) * 500),
                    page < 4,
                    false,
                    5,
                    CreateFileChanges(11 + (page * 500), 500, pair.RemoteRootNodeId)))
                .ToArray();
            FakeSyncPairWork inner = new();
            FakeRemoteChangeFeedReader feed = new(pages);
            RemoteChangeAwareSyncPairWork work = new(inner, feed, new FakeSyncStateStore());

            await work.RunOnceAsync(pair, SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.Multiple(() =>
            {
                Assert.That(inner.RunCallCount, Is.EqualTo(3));
                Assert.That(inner.LastRequest?.IsFull, Is.False);
                Assert.That(inner.LastRequest?.LocalChangedPaths, Has.Count.EqualTo(500));
                Assert.That(
                    feed.AcknowledgedBatches,
                    Is.EqualTo(new[] { pages[1], pages[3], pages[4] }));
            });
        }

        [Test]
        public async Task RunOnceAsync_ExpiredCursorResumesFromTheEndOfTheRetainedFeed()
        {
            SyncPairSettings pair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            string pairId = pair.Id.ToString("D");
            RemoteChangeFeedBatch expired = new(pairId, 0, 0, false, true, 15, []);
            RemoteChangeFeedBatch retained = new(
                pairId, 15, 515, true, false, 15, CreateFileChanges(16, 500, Guid.NewGuid()));
            RemoteChangeFeedBatch head = new(
                pairId, 515, 520, false, false, 15, CreateFileChanges(516, 5, Guid.NewGuid()));
            FakeSyncPairWork inner = new();
            FakeRemoteChangeFeedReader feed = new(expired, retained, head);
            RemoteChangeAwareSyncPairWork work = new(inner, feed, new FakeSyncStateStore());

            await work.RunOnceAsync(pair, SyncRunRequest.Full);

            Assert.Multiple(() =>
            {
                Assert.That(inner.RunCallCount, Is.EqualTo(1));
                Assert.That(inner.LastRequest?.IsFull, Is.True);
                Assert.That(inner.LastRequest?.RemoteChanges.IsEmpty, Is.True);
                Assert.That(
                    feed.ReadFromCursorRequests.Select(static request => request.SinceCursor),
                    Is.EqualTo(new[] { 15L, 515L }));
                Assert.That(feed.FullResyncAcknowledgedBatches, Is.EqualTo(new[] { head }));
            });
        }
    }
}
