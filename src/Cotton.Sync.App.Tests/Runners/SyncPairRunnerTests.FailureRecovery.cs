// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Sdk;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.Status;
using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.App.Tests.Runners
{
    public partial class SyncPairRunnerTests
    {
        private const HttpStatusCode StorageFull = (HttpStatusCode)507;

        [TestCase(SyncRunCause.Periodic)]
        [TestCase(SyncRunCause.CheckNow)]
        public async Task FailedLocalChange_IsRetriedByLaterFullRequestAndClearsError(SyncRunCause cause)
        {
            FakeSyncPairWork work = CreateWorkFailingOnce();
            SyncPairRunner runner = CreateVirtualFilesRunner(work);
            Assert.ThrowsAsync<CottonApiException>(
                async () => await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/a.txt"])));

            await runner.SyncNowAsync(SyncRunRequest.ForFull(cause));

            Assert.Multiple(() =>
            {
                Assert.That(work.Requests, Has.Count.EqualTo(2));
                Assert.That(work.Requests[1].LocalChangedPaths, Is.EqualTo(new[] { "Docs/a.txt" }));
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
                Assert.That(runner.Status.LastError, Is.Null);
            });
        }

        [Test]
        public async Task FailedLocalChange_DoesNotDelayOtherChangesOrLoseItsError()
        {
            FakeSyncPairWork work = CreateWorkFailingOnce();
            SyncPairRunner runner = CreateVirtualFilesRunner(work);
            Assert.ThrowsAsync<CottonApiException>(
                async () => await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/a.txt"])));

            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/b.txt"]));
            await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.RealtimeRemoteChange));
            SyncPairStatus statusAfterOtherChanges = runner.Status;
            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/a.txt"]));

            Assert.Multiple(() =>
            {
                Assert.That(work.Requests[1].LocalChangedPaths, Is.EqualTo(new[] { "Docs/b.txt" }));
                Assert.That(work.Requests[2].LocalChangedPaths, Is.Empty);
                Assert.That(statusAfterOtherChanges.State, Is.EqualTo(SyncPairRunState.Error));
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
            });
        }

        [Test]
        public async Task FailedLocalChanges_AreClearedByDifferentPasses()
        {
            FakeSyncPairWork work = CreateWorkFailingOnce();
            SyncPairRunner runner = CreateVirtualFilesRunner(work);
            LocalPathRename rename = new("Docs/a.txt", "Docs/b.txt");
            Assert.ThrowsAsync<CottonApiException>(async () => await runner.SyncNowAsync(
                SyncRunRequest.ForLocalChangedPaths(
                    ["Docs/a.txt", "Docs/b.txt", "Docs/c.txt", "Docs/d.txt"], ["Docs/d.txt"], localRenames: [rename])));

            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/a.txt", "Docs/b.txt", "Docs/c.txt", "Docs/d.txt"]));
            SyncPairStatus statusAfterPartialPass = runner.Status;
            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(
                ["Docs/a.txt", "Docs/b.txt"], [], localRenames: [rename]));
            SyncPairStatus statusAfterRename = runner.Status;
            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/d.txt"], ["Docs/d.txt"]));

            Assert.Multiple(() =>
            {
                Assert.That(statusAfterPartialPass.State, Is.EqualTo(SyncPairRunState.Error));
                Assert.That(statusAfterRename.State, Is.EqualTo(SyncPairRunState.Error));
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
            });
        }

        [Test]
        public async Task FailedLocalChange_IsKeptWhileItsRetryFails()
        {
            FakeSyncPairWork work = CreateWorkFailingOnce();
            work.Failures = [CreateStorageFullFailure(), CreateStorageFullFailure()];
            SyncPairRunner runner = CreateVirtualFilesRunner(work);
            SyncRunRequest periodic = SyncRunRequest.ForFull(SyncRunCause.Periodic);
            Assert.ThrowsAsync<CottonApiException>(
                async () => await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/a.txt"])));
            Assert.ThrowsAsync<CottonApiException>(async () => await runner.SyncNowAsync(periodic));
            SyncPairStatus statusAfterFailedRetry = runner.Status;

            await runner.SyncNowAsync(periodic);

            Assert.Multiple(() =>
            {
                Assert.That(statusAfterFailedRetry.State, Is.EqualTo(SyncPairRunState.Error));
                Assert.That(work.Requests[2].LocalChangedPaths, Is.EqualTo(new[] { "Docs/a.txt" }));
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
            });
        }

        [Test]
        public async Task FailedFolderScan_IsClearedOnlyByAnotherWholeFolderPass()
        {
            FakeSyncPairWork work = CreateWorkFailingOnce();
            SyncPairRunner runner = CreateVirtualFilesRunner(work);
            Assert.ThrowsAsync<CottonApiException>(
                async () => await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Manual)));

            await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Periodic));
            SyncPairStatus statusAfterChangeCheck = runner.Status;
            await runner.SyncNowAsync(
                SyncRunRequest.ForFull(SyncRunCause.Periodic | SyncRunCause.InternalMaintenance));

            Assert.Multiple(() =>
            {
                Assert.That(statusAfterChangeCheck.State, Is.EqualTo(SyncPairRunState.Error));
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
            });
        }

        [Test]
        public async Task FailedMirrorPass_IsClearedByNextPeriodicPass()
        {
            FakeSyncPairWork work = CreateWorkFailingOnce();
            SyncPairRunner runner = CreateRunner(
                CreatePair(isEnabled: true), work, NoDelayRetryOptions(maxAttempts: 1));
            Assert.ThrowsAsync<CottonApiException>(
                async () => await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Manual)));

            await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
        }

        [Test]
        public async Task ReviewRequest_SurvivesLaterOrdinaryFailureAndRecovery()
        {
            FakeSyncPairWork work = CreateWorkFailingOnce();
            work.Failures =
            [
                new SyncActionRequiredException("Remote delete blocked by mass-delete guard."),
                CreateStorageFullFailure(),
            ];
            SyncPairRunner runner = CreateVirtualFilesRunner(work);
            Assert.ThrowsAsync<SyncActionRequiredException>(
                async () => await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Old"], ["Old"])));
            Assert.ThrowsAsync<CottonApiException>(
                async () => await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Docs/a.txt"])));

            await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.Multiple(() =>
            {
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Error));
                Assert.That(runner.Status.LastError, Does.StartWith("Remote delete blocked"));
            });
        }

        private static FakeSyncPairWork CreateWorkFailingOnce()
        {
            return new FakeSyncPairWork { Failures = [CreateStorageFullFailure()] };
        }

        private static CottonApiException CreateStorageFullFailure()
        {
            return new CottonApiException(StorageFull, null, "Cotton API request failed with status 507.");
        }

        private static SyncPairRunner CreateVirtualFilesRunner(FakeSyncPairWork work)
        {
            return CreateRunner(
                CreatePair(isEnabled: true, mode: SyncPairMode.WindowsVirtualFiles),
                work,
                NoDelayRetryOptions(maxAttempts: 1));
        }
    }
}
