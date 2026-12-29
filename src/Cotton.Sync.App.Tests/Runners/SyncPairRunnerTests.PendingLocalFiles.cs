// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.Status;

namespace Cotton.Sync.App.Tests.Runners
{
    public partial class SyncPairRunnerTests
    {
        private const string BusyFilePath = "Docs/locked.txt";

        [Test]
        public async Task SyncNowAsync_WaitsQuietlyForPendingFilesAndRecovers()
        {
            FakeSyncPairWork work = new() { Failures = [CreatePendingFiles()] };
            SyncPairRunner runner = CreateRunner(CreatePair(isEnabled: true), work, NoDelayRetryOptions());

            await runner.SyncNowAsync();

            SyncPairStatus waiting = runner.Status;
            bool wasPending = runner.HasPendingLocalFiles;
            await runner.RetryPendingLocalFilesAsync();
            Assert.Multiple(() =>
            {
                Assert.That(waiting.State, Is.EqualTo(SyncPairRunState.Waiting));
                Assert.That(waiting.LastError, Does.Contain(BusyFilePath));
                Assert.That(wasPending, Is.True);
                Assert.That(work.LastRequest!.LocalChangedPaths, Is.EqualTo(new[] { BusyFilePath }));
                Assert.That(runner.HasPendingLocalFiles, Is.False);
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
                Assert.That(runner.Status.LastError, Is.Null);
            });
        }

        [Test]
        public async Task RetryPendingLocalFilesAsync_KeepsWaitingWhileFilesStayBusy()
        {
            FakeSyncPairWork work = new() { Failures = [CreatePendingFiles(), CreatePendingFiles()] };
            SyncPairRunner runner = CreateRunner(CreatePair(isEnabled: true), work, NoDelayRetryOptions());
            await runner.SyncNowAsync();

            await runner.RetryPendingLocalFilesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(work.RunCount, Is.EqualTo(2));
                Assert.That(runner.HasPendingLocalFiles, Is.True);
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Waiting));
            });
        }

        [Test]
        public async Task RetryPendingLocalFilesAsync_DoesNothingWithoutPendingFiles()
        {
            FakeSyncPairWork work = new();
            SyncPairRunner runner = CreateRunner(CreatePair(isEnabled: true), work, NoDelayRetryOptions());

            await runner.RetryPendingLocalFilesAsync();

            Assert.That(work.RunCount, Is.Zero);
        }

        [Test]
        public async Task SyncNowAsync_SynchronizesOtherChangesWhileFilesStayPending()
        {
            FakeSyncPairWork work = new() { Failures = [CreatePendingFiles()] };
            SyncPairRunner runner = CreateRunner(CreatePair(isEnabled: true), work, NoDelayRetryOptions());
            await runner.SyncNowAsync();

            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths(["Notes/todo.txt"]));

            Assert.Multiple(() =>
            {
                Assert.That(work.LastRequest!.LocalChangedPaths, Is.EqualTo(new[] { "Notes/todo.txt" }));
                Assert.That(runner.HasPendingLocalFiles, Is.True);
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Waiting));
            });
        }

        [Test]
        public async Task SyncNowAsync_FullPassIncludesPendingFiles()
        {
            FakeSyncPairWork work = new() { Failures = [CreatePendingFiles()] };
            SyncPairRunner runner = CreateRunner(CreatePair(isEnabled: true), work, NoDelayRetryOptions());
            await runner.SyncNowAsync();

            await runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.Multiple(() =>
            {
                Assert.That(work.LastRequest!.IsFull, Is.True);
                Assert.That(work.LastRequest.LocalChangedPaths, Is.EqualTo(new[] { BusyFilePath }));
                Assert.That(runner.HasPendingLocalFiles, Is.False);
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
            });
        }

        [Test]
        public async Task RetryPendingLocalFilesAsync_TransientFailureKeepsPendingFiles()
        {
            FakeSyncPairWork work = new()
            {
                Failures = [CreatePendingFiles(), new HttpRequestException("Connection refused.")],
            };
            SyncPairRunner runner = CreateRunner(
                CreatePair(isEnabled: true),
                work,
                NoDelayRetryOptions(maxAttempts: 1));
            await runner.SyncNowAsync();

            Assert.ThrowsAsync<HttpRequestException>(() => runner.RetryPendingLocalFilesAsync());

            Assert.That(runner.HasPendingLocalFiles, Is.True);
            await runner.RetryPendingLocalFilesAsync();
            Assert.That(runner.HasPendingLocalFiles, Is.False);
            Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
        }

        [Test]
        public async Task PauseAsync_KeepsPendingFilesUntilResume()
        {
            FakeSyncPairWork work = new() { Failures = [CreatePendingFiles()] };
            SyncPairRunner runner = CreateRunner(CreatePair(isEnabled: true), work, NoDelayRetryOptions());
            await runner.SyncNowAsync();

            await runner.PauseAsync();
            await runner.RetryPendingLocalFilesAsync();
            int runCountWhilePaused = work.RunCount;
            await runner.ResumeAsync();
            await runner.RetryPendingLocalFilesAsync();

            Assert.Multiple(() =>
            {
                Assert.That(runCountWhilePaused, Is.EqualTo(1));
                Assert.That(runner.HasPendingLocalFiles, Is.False);
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
            });
        }

        [Test]
        public async Task StopAsync_DropsPendingFiles()
        {
            FakeSyncPairWork work = new() { Failures = [CreatePendingFiles()] };
            SyncPairRunner runner = CreateRunner(CreatePair(isEnabled: true), work, NoDelayRetryOptions());
            await runner.SyncNowAsync();

            await runner.StopAsync();

            Assert.That(runner.HasPendingLocalFiles, Is.False);
        }

        [Test]
        public async Task SyncNowAsync_PendingFilesDoNotHideRequiredUserAction()
        {
            const string error = "Remote delete blocked by mass-delete guard.";
            FakeSyncPairWork work = new()
            {
                Failures = [new SyncActionRequiredException(error), CreatePendingFiles()],
            };
            SyncPairRunner runner = CreateRunner(
                CreatePair(isEnabled: true),
                work,
                NoDelayRetryOptions(maxAttempts: 1));
            Assert.ThrowsAsync<SyncActionRequiredException>(
                () => runner.SyncNowAsync(SyncRunRequest.ForFull(SyncRunCause.Periodic)));

            await runner.SyncNowAsync(SyncRunRequest.ForLocalChangedPaths([BusyFilePath]));

            Assert.Multiple(() =>
            {
                Assert.That(runner.HasPendingLocalFiles, Is.True);
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Error));
                Assert.That(runner.Status.LastError, Is.EqualTo(error));
            });
        }

        private static LocalFilesPendingException CreatePendingFiles()
        {
            return new LocalFilesPendingException(
                BusyFilePath,
                SyncRunRequest.ForLocalChangedPaths([BusyFilePath]),
                "The file is being used by another process.");
        }
    }
}
