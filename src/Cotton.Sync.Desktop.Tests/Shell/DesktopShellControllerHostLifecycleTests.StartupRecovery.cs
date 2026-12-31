// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Status;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.Diagnostics;
using Cotton.Sync.Desktop.Composition;
using System.Text.Json;

namespace Cotton.Sync.Desktop.Tests.Shell
{
    public partial class DesktopShellControllerHostLifecycleTests
    {
        [Test]
        public async Task StartupFailure_RetriesUntilSyncStartsAndReportsOnce()
        {
            DesktopAppPaths paths = DesktopAppPaths.CreateForDataDirectory(_tempDirectory);
            Uri serverUrl = new("https://cotton.example.test/");
            FakeDesktopApplicationHost host = FakeDesktopApplicationHost.Create(serverUrl);
            host.App.StartSyncException = new TimeoutException("Windows shell helper timed out.");
            host.App.StartSyncFailuresRemaining = 2;
            using DesktopShellController controller = CreateController(paths,
                new QueueingDesktopSyncApplicationFactory(host.Host),
                syncStartupRetryBaseDelay: TimeSpan.FromMilliseconds(1));
            int reportedErrors = 0;
            controller.ActivityReported += (_, activity) =>
            {
                if (activity.Kind == "Error")
                {
                    Interlocked.Increment(ref reportedErrors);
                }
            };

            await controller.SignInWithBrowserAsync(serverUrl.AbsoluteUri);
            await host.App.StartSyncSucceeded.Task.WaitAsync(TestTimeouts.Completion);

            Assert.Multiple(() =>
            {
                Assert.That(host.App.StartSyncCalls, Is.EqualTo(3));
                Assert.That(reportedErrors, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task RemoveSyncPair_RestartsSyncWhenInterruptedRemovalLeavesItStopped()
        {
            DesktopAppPaths paths = DesktopAppPaths.CreateForDataDirectory(_tempDirectory);
            Uri serverUrl = new("https://cotton.example.test/");
            FakeDesktopApplicationHost host = FakeDesktopApplicationHost.Create(serverUrl);
            host.App.DeleteSyncPairException = new TimeoutException("Windows shell helper timed out.");
            host.App.DeleteStopsSync = true;
            using DesktopShellController controller = CreateController(paths,
                new QueueingDesktopSyncApplicationFactory(host.Host),
                syncStartupRetryBaseDelay: TimeSpan.FromMilliseconds(1));
            await controller.SignInWithBrowserAsync(serverUrl.AbsoluteUri);
            await controller.SyncAllAsync();

            Assert.ThrowsAsync<TimeoutException>(() => controller.RemoveSyncPairAsync(Guid.NewGuid()));

            Assert.That(
                () => host.App.IsSyncStarted,
                Is.True.After((int)TestTimeouts.Completion.TotalMilliseconds, 10));
            Assert.That(host.App.StartSyncCalls, Is.EqualTo(2));
        }

        [TestCase("sync")]
        [TestCase("resume")]
        [TestCase("enable")]
        public async Task StartupFailure_PreservesEnabledSettingAndUserCommandRetries(string command)
        {
            DesktopAppPaths paths = DesktopAppPaths.CreateForDataDirectory(_tempDirectory);
            Uri serverUrl = new("https://cotton.example.test/");
            SqliteSyncPairSettingsStore store = new(paths.AppDatabasePath);
            await store.InitializeAsync();
            SyncPairSettings pair = CreateSyncPair(isEnabled: true);
            pair.LocalRootPath = _tempDirectory;
            await store.UpsertAsync(pair);
            FakeDesktopApplicationHost host = FakeDesktopApplicationHost.Create(serverUrl);
            host.App.StartSyncException = new IOException("Cloud Files connection failed.");
            host.StatusPublisher.Publish(new SyncAppStatus(true,
                [new SyncPairStatus(pair.Id, pair.DisplayName, SyncPairRunState.Stopped, null, null, DateTime.UtcNow)], DateTime.UtcNow));
            using DesktopShellController controller = CreateController(paths,
                new QueueingDesktopSyncApplicationFactory(host.Host), syncPairStore: store,
                syncStartupRetryBaseDelay: TestTimeouts.Completion);
            TaskCompletionSource<DesktopSyncPairStatusSnapshot> failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.StatusChanged += (_, status) =>
            {
                DesktopSyncPairStatusSnapshot? item = status.SyncPairs.FirstOrDefault(item => item.Status == "Error");
                if (item is not null)
                {
                    failure.TrySetResult(item);
                }
            };

            await controller.SignInWithBrowserAsync(serverUrl.AbsoluteUri);
            DesktopSyncPairStatusSnapshot failedPair = await failure.Task.WaitAsync(TestTimeouts.Completion);
            Assert.That(failedPair.LastError, Does.Contain("Sync could not start."));
            Assert.That((await store.GetAsync(pair.Id))!.IsEnabled, Is.True);
            JsonElement failedLifecycle = await ReadSyncLifecycleDiagnosticsAsync(controller);
            Assert.That(failedLifecycle.GetProperty("syncCoreState").GetString(), Is.EqualTo("startFailed"));

            host.App.StartSyncException = null;
            switch (command)
            {
                case "sync":
                    await controller.SyncAllAsync();
                    break;
                case "resume":
                    await controller.ResumeAllAsync();
                    break;
                case "enable":
                    await controller.SetSyncPairEnabledAsync(pair.Id, true);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(command));
            }

            JsonElement recoveredLifecycle = await ReadSyncLifecycleDiagnosticsAsync(controller);
            Assert.Multiple(() =>
            {
                Assert.That(host.App.StartSyncCalls, Is.EqualTo(2));
                Assert.That(recoveredLifecycle.GetProperty("syncCoreState").GetString(), Is.EqualTo("running"));
            });
        }
    }
}
