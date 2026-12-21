// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.App.Tests.Runners
{
    public partial class SyncEnginePairWorkTests
    {
        [Test]
        public void MissingOnlineOnlyFiles_KeepsPathsBeyondActivityLimit()
        {
            FakeSyncEngine engine = new();
            SyncEnginePairWork work = new(engine);
            SyncPairSettings pair = CreateSyncPair(Guid.NewGuid());
            pair.Mode = SyncPairMode.WindowsVirtualFiles;
            string[] paths = Enumerable.Range(1, 41).Select(i => $"Media/{i}.mp4").ToArray();
            foreach (string path in paths)
            {
                engine.ResultToReturn.RecordActivity(SyncActivity.MissingOnlineOnlyFile(path), 0);
            }

            MissingOnlineOnlyFilesException? error = Assert.ThrowsAsync<MissingOnlineOnlyFilesException>(
                async () => await work.RunOnceAsync(pair));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Paths, Is.EquivalentTo(paths));
                Assert.That(error.Message, Does.Contain("41 online-only files"));
                Assert.That(error.Message, Does.Contain("kept the cloud copies"));
                Assert.That(error.Message, Does.Contain(paths[0]));
                Assert.That(error.Message, Does.Not.Contain("Cotton web"));
                Assert.That(engine.RunOnceCallCount, Is.EqualTo(1));
            });
        }

        [Test]
        public void MissingOnlineOnlyFiles_DeferredUploadsStillRequireNormalReconciliation()
        {
            FakeSyncEngine engine = new();
            SyncEnginePairWork work = new(engine);
            SyncPairSettings pair = CreateSyncPair(Guid.NewGuid());
            pair.Mode = SyncPairMode.WindowsVirtualFiles;
            engine.ResultToReturn.RecordActivity(SyncActivity.MissingOnlineOnlyFile("Media/video.mp4"), 0);
            engine.ResultToReturn.RecordDeferredLocalPath("Media/subtitles.srt");

            SyncActionRequiredException? error = Assert.ThrowsAsync<SyncActionRequiredException>(
                async () => await work.RunOnceAsync(pair));

            Assert.That(error, Is.Not.InstanceOf<MissingOnlineOnlyFilesException>());
            Assert.That(engine.ResultToReturn.MissingOnlineOnlyPaths, Is.Empty);
        }

        [Test]
        public async Task MissingOnlineOnlyFiles_MapsAReadOnlyScopeWithoutChangeEvidence()
        {
            FakeSyncEngine engine = new();
            SyncEnginePairWork work = new(engine);
            SyncPairSettings pair = CreateSyncPair(Guid.NewGuid());
            pair.Mode = SyncPairMode.WindowsVirtualFiles;
            string[] paths = ["Media/course.mp4"];

            await work.RunOnceAsync(pair, SyncRunRequest.ForMissingOnlineOnlyFiles(paths));

            SyncRunOptions options = engine.LastOptions!;
            Assert.Multiple(() =>
            {
                Assert.That(options.Scope.IsFull, Is.False);
                Assert.That(options.Scope.MissingOnlineOnlyPaths, Is.EqualTo(paths));
                Assert.That(options.Scope.LocalChangedPaths, Is.Empty);
                Assert.That(options.Scope.LocalDeletedPaths, Is.Empty);
                Assert.That(options.Scope.LocalRenames, Is.Empty);
                Assert.That(options.AllowInitialVirtualFilesStreaming, Is.False);
                Assert.That(options.RestoreMissingRemoteOnlyPlaceholders, Is.False);
                Assert.That(options.ApprovedRemoteDeletePlan, Is.Null);
            });
        }
    }
}
