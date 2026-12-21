// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDehydrationPairWorkTests
    {
        [TestCase(SyncRunCause.RealtimeRemoteChange, false)]
        [TestCase(SyncRunCause.Periodic, false)]
        [TestCase(SyncRunCause.Resume, false)]
        [TestCase(SyncRunCause.CheckNow, false)]
        [TestCase(SyncRunCause.RealtimeRemoteChange | SyncRunCause.Manual, true)]
        [TestCase(SyncRunCause.RealtimeRemoteChange | SyncRunCause.LocalChangeOverflow, true)]
        [TestCase(SyncRunCause.RealtimeRemoteChange | SyncRunCause.LocalWatcherError, true)]
        [TestCase(SyncRunCause.RealtimeRemoteChange | SyncRunCause.InitialPopulation, true)]
        public async Task RunOnceAsync_CompletedPinsWithEmptyFeedOnlyRunMandatoryFullScans(
            SyncRunCause causes, bool requiresFullScan)
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            string[] paths = ["Videos/one.mp4", "Videos/two.mp4"];
            FakeSyncStateStore store = new();
            foreach (string path in paths)
            {
                store.UpsertEntry(CreatePlaceholderState(pair, path));
            }

            RecordingSyncPairWork engine = new();
            EmptyAvailabilityChangeFeed feed = new();
            FakeCloudFilesAdapter cloudFiles = new();
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                new RemoteChangeAwareSyncPairWork(engine, feed), store, cloudFiles, new FakeContentHasher("remote-hash"),
                readDiskState: path => cloudFiles.HydratedPaths.Any(item => Path.GetFileName(item) == Path.GetFileName(path))
                    ? CreatePinnedHydratedDiskState()
                    : CreatePinnedRemoteOnlyDiskState());
            SyncRunRequest request = SyncRunRequest.ForFull(causes).Merge(SyncRunRequest.ForLocalChangedPaths(paths));

            await work.RunOnceAsync(pair, request);

            Assert.Multiple(() =>
            {
                Assert.That(cloudFiles.HydratedPaths, Is.EquivalentTo(paths));
                Assert.That(feed.Reads, Is.EqualTo(1));
                Assert.That(engine.Requests, Has.Count.EqualTo(requiresFullScan ? 1 : 0));
                if (requiresFullScan)
                {
                    Assert.That(engine.Requests.Single().IsFull, Is.True);
                    Assert.That(engine.Requests.Single().Causes, Is.EqualTo(request.Causes));
                }
            });
        }
    }
}
