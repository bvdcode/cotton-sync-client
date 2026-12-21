// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.Status;
using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.App.Tests.Runners
{
    public partial class SyncPairRunnerTests
    {
        [Test]
        public async Task CheckNow_MissingOnlineOnlyFilesChecksTheFeedThenOnlyTheUncertainPaths()
        {
            string[] paths = Enumerable.Range(1, 41).Select(index => $"Courses/{index}.mp4").ToArray();
            FakeSyncPairWork work = new() { Failures = [new MissingOnlineOnlyFilesException(paths)] };
            SyncPairRunner runner = CreateRunner(CreatePair(true, mode: SyncPairMode.WindowsVirtualFiles), work);
            Assert.ThrowsAsync<MissingOnlineOnlyFilesException>(() => runner.SyncNowAsync());
            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Other/report.txt"]));
            Assert.That(runner.Status.LastError, Is.Not.Null);
            Assert.That(work.Requests, Has.Count.EqualTo(2));

            await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.CheckNow));

            Assert.That(work.Requests, Has.Count.EqualTo(4));
            Assert.That(work.Requests[2].Causes, Is.EqualTo(SyncRunCause.CheckNow));
            AssertVerification(work.Requests[3], paths);
            Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
        }

        [Test]
        public async Task PendingParentDelete_AfterAmbiguousFullPassRunsWithoutAnotherEvent()
        {
            string[] paths = ["Courses/a.mp4", "Courses/b.mp4"];
            BlockingFirstFailureSyncPairWork work = new(new MissingOnlineOnlyFilesException(paths));
            SyncPairRunner runner = CreateRunner(CreatePair(true, mode: SyncPairMode.WindowsVirtualFiles), work);
            Task full = runner.SyncNowAsync();
            await work.WaitForFirstRunAsync(TimeSpan.FromSeconds(5));
            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Courses"], ["Courses"]));
            work.ReleaseFirstRun();
            await full.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.That(work.Requests, Has.Count.EqualTo(3));
            Assert.That(work.Requests[1].LocalDeletedPaths, Is.EqualTo(new[] { "Courses" }));
            AssertVerification(work.Requests[2], paths);
            Assert.That(runner.Status.LastError, Is.Null);
        }

        [Test]
        public void QueuedChangesRetainMissingPathsFromBothPasses()
        {
            const string first = "Alpha/first.txt";
            const string second = "Beta/second.txt";
            SyncPairRequestQueue queue = new(false);
            Assert.That(queue.TryStart(SyncRunRequest.Full), Is.True);
            queue.FinishAfterFailure(new MissingOnlineOnlyFilesException([first]));

            Assert.That(queue.TryStart(SyncRunRequest.ForLocalChangedPaths(["Beta"])), Is.True);
            Assert.That(queue.TryStart(SyncRunRequest.ForLocalChangedPaths([second])), Is.False);
            Assert.That(queue.TryProcessQueuedChanges(new MissingOnlineOnlyFilesException([second])), Is.True);
            Assert.That(queue.CompletePassOrTakeQueued(), Is.True);
            AssertVerification(queue.GetActiveRequest(), [first, second]);

            queue.FinishAfterFailure(new MissingOnlineOnlyFilesException([first]));
            Assert.That(queue.TryStart(SyncRunRequest.ForFull(SyncRunCause.CheckNow)), Is.True);
            Assert.That(queue.CompletePassOrTakeQueued(), Is.True);
            AssertVerification(queue.GetActiveRequest(), [first]);
        }

        [Test]
        public void MissingPathsBeyondTheLimitRequireAFullCheck()
        {
            string[] paths = Enumerable.Range(0, SyncRunScope.MaximumMissingOnlineOnlyPaths)
                .Select(index => $"Alpha/{index}.txt").ToArray();
            SyncPairRequestQueue queue = new(false);
            Assert.That(queue.TryStart(SyncRunRequest.Full), Is.True);
            queue.FinishAfterFailure(new MissingOnlineOnlyFilesException(paths));

            Assert.That(queue.TryStart(SyncRunRequest.ForLocalChangedPaths(["Beta"])), Is.True);
            Assert.That(queue.TryStart(SyncRunRequest.ForLocalChangedPaths(["Beta/second.txt"])), Is.False);
            MissingOnlineOnlyFilesException missing = new(["Beta/second.txt"]);
            Assert.That(queue.TryProcessQueuedChanges(missing), Is.False);
            queue.FinishAfterFailure(missing);

            Assert.That(queue.TryStart(SyncRunRequest.ForFull(SyncRunCause.CheckNow)), Is.True);
            SyncRunRequest request = queue.GetActiveRequest();
            Assert.That(request.IsFull, Is.True);
            Assert.That(request.Causes.HasFlag(SyncRunCause.Manual), Is.True);
            Assert.That(request.MissingOnlineOnlyPaths, Is.Empty);
        }

        [Test]
        public void MissingOnlineOnlyFiles_StillMissingAfterParentChangeRemainScheduledForVerification()
        {
            string[] paths = ["Courses/a.mp4"];
            SyncRunRequest change = SyncRunRequest.ForLocalChangedPaths(["Courses"]);
            SyncPairRequestQueue queue = new(false);
            queue.TryStart(SyncRunRequest.Full);
            queue.FinishAfterFailure(new MissingOnlineOnlyFilesException(paths));
            Assert.That(queue.TryStart(change), Is.True);
            Assert.That(queue.CompletePassOrTakeQueued(), Is.True);
            AssertVerification(queue.GetActiveRequest(), paths);
            queue.FinishAfterFailure(new MissingOnlineOnlyFilesException(paths));
            Assert.That(queue.TryStart(SyncRunRequest.ForFull(SyncRunCause.CheckNow)), Is.True);
            Assert.That(queue.GetActiveRequest().Causes, Is.EqualTo(SyncRunCause.CheckNow));
            Assert.That(queue.CompletePassOrTakeQueued(), Is.True);
            AssertVerification(queue.GetActiveRequest(), paths);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task PauseAsync_RetainsMoveThatArrivedBeforePause(bool alreadyRunning)
        {
            BlockingFirstRunSyncPairWork work = new();
            SyncPairRunner runner = CreateRunner(CreatePair(true, mode: SyncPairMode.WindowsVirtualFiles), work);
            LocalPathRename rename = new("Library/Reports", "Reports");
            SyncRunRequest move = SyncRunRequest.ForLocalChangedPaths([rename.SourcePath, rename.TargetPath],
                [rename.SourcePath], localRenames: [rename]);
            Task active = runner.SyncNowAsync(alreadyRunning ? move : SyncRunRequest.Full);
            await work.WaitForRunAsync(TimeSpan.FromSeconds(5));
            if (!alreadyRunning)
            {
                await runner.SyncNowAsync(move);
            }
            await runner.PauseAsync();
            await active.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(work.Requests, Has.Count.EqualTo(1));
            await runner.ResumeAsync();
            await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Resume));

            Assert.That(work.Requests, Has.Count.EqualTo(3));
            SyncRunRequest resumed = work.Requests.Last();
            Assert.Multiple(() =>
            {
                Assert.That(resumed.IsFull, Is.False);
                Assert.That(resumed.LocalRenames.Single(), Is.SameAs(rename));
                Assert.That(resumed.LocalDeletedPaths, Is.EqualTo(move.LocalDeletedPaths));
                Assert.That(resumed.LocalChangedPaths, Is.EqualTo(move.LocalChangedPaths));
                Assert.That(resumed.ApprovedRemoteDeletePlan, Is.Null);
            });
        }

        private static void AssertVerification(SyncRunRequest request, string[] paths)
        {
            Assert.Multiple(() =>
            {
                Assert.That(request.IsFull, Is.False);
                Assert.That(request.LocalChangedPaths, Is.Empty);
                Assert.That(request.LocalDeletedPaths, Is.Empty);
                Assert.That(request.LocalRenames, Is.Empty);
                Assert.That(request.MissingOnlineOnlyPaths, Is.EquivalentTo(paths));
                Assert.That(request.ApprovedRemoteDeletePlan, Is.Null);
            });
        }
    }
}
