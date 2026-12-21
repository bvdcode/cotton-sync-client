// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.Startup;

namespace Cotton.Sync.Desktop.Tests.Shell
{
    public class VisualSmokeShellControllerTests
    {
        [Test]
        public async Task LoadAsync_ReturnsSignedInDashboardSnapshot()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.Dashboard);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.True);
                Assert.That(snapshot.ServerUrl, Is.EqualTo(new Uri("https://app.cottoncloud.dev/")));
                Assert.That(snapshot.AccountName, Is.EqualTo("qa@cottoncloud.dev"));
                Assert.That(snapshot.SyncPairs, Has.Count.EqualTo(2));
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Idle"));
                Assert.That(snapshot.SyncPairs[0].LastSyncedAtUtc, Is.Not.Null);
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSignedOutEmptySnapshotForConnectingScenario()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.Connecting);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.False);
                Assert.That(snapshot.AccountName, Is.EqualTo("Signed out"));
                Assert.That(snapshot.SyncPairs, Is.Empty);
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsErrorPairForErrorScenario()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.Error);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Error"));
                Assert.That(
                    snapshot.SyncPairs[0].LastError,
                    Is.EqualTo(DesktopActionRequiredMessageResolver.MissingDesktopSyncChangesApiMessage));
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSyncingPairForProgressScenario()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.Progress);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.True);
                Assert.That(snapshot.SyncPairs, Has.Count.EqualTo(2));
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Syncing"));
                Assert.That(snapshot.SyncPairs[0].LastError, Is.Null);
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSyncingPairForManySmallDownloadScenario()
        {
            using VisualSmokeShellController controller =
                VisualSmokeShellController.Create(DesktopVisualSmokeScenario.ManySmallDownload);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.True);
                Assert.That(snapshot.SyncPairs, Has.Count.EqualTo(2));
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Syncing"));
                Assert.That(snapshot.SyncPairs[0].LastError, Is.Null);
            });
        }

        [Test]
        public async Task LoadAsync_HydrationProgressEmitsMonotonicAggregateAndResettingTransfers()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(
                DesktopVisualSmokeScenario.HydrationProgress,
                TimeSpan.FromMilliseconds(1));
            List<DesktopRunProgressSnapshot> runProgress = new List<DesktopRunProgressSnapshot>();
            List<DesktopTransferProgressSnapshot> transferProgress = new List<DesktopTransferProgressSnapshot>();
            TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.RunProgressChanged += (_, progress) =>
            {
                lock (runProgress)
                {
                    runProgress.Add(progress);
                }

                if (progress.IsCompleted)
                {
                    completion.TrySetResult(true);
                }
            };
            controller.TransferProgressChanged += (_, progress) =>
            {
                lock (transferProgress)
                {
                    transferProgress.Add(progress);
                }
            };

            DesktopShellSnapshot snapshot = await controller.LoadAsync();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));

            DesktopRunProgressSnapshot[] runSnapshots;
            DesktopTransferProgressSnapshot[] transferSnapshots;
            lock (runProgress)
            {
                runSnapshots = [.. runProgress];
            }

            lock (transferProgress)
            {
                transferSnapshots = [.. transferProgress];
            }

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Syncing"));
                Assert.That(runSnapshots, Has.Length.EqualTo(101));
                Assert.That(
                    runSnapshots.Select(static progress => progress.Stage),
                    Is.All.EqualTo(SyncRunProgressStage.HydratingCloudFiles));
                Assert.That(runSnapshots.Select(static progress => progress.FilesTotal), Is.All.EqualTo(2000));
                Assert.That(
                    runSnapshots.Select(static progress => progress.FilesCompleted),
                    Is.Ordered.Ascending);
                Assert.That(runSnapshots[^1].IsCompleted, Is.True);
                Assert.That(runSnapshots[^1].FilesCompleted, Is.EqualTo(2000));
                Assert.That(transferSnapshots, Has.Length.EqualTo(150));
                Assert.That(
                    transferSnapshots.Where(static progress => progress.TransferredBytes == 0)
                        .Select(static progress => progress.RelativePath)
                        .Distinct()
                        .ToArray(),
                    Has.Length.EqualTo(50));
                Assert.That(
                    transferSnapshots.Where(static progress => progress.IsCompleted).ToArray(),
                    Has.Length.EqualTo(50));
            });
        }

        [Test]
        public async Task LoadAsync_DehydrationProgressEmitsMonotonicAggregateWithoutTransfers()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(
                DesktopVisualSmokeScenario.DehydrationProgress,
                TimeSpan.FromMilliseconds(1));
            List<DesktopRunProgressSnapshot> runProgress = new List<DesktopRunProgressSnapshot>();
            List<DesktopTransferProgressSnapshot> transferProgress = new List<DesktopTransferProgressSnapshot>();
            TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.RunProgressChanged += (_, progress) =>
            {
                lock (runProgress)
                {
                    runProgress.Add(progress);
                }

                if (progress.IsCompleted)
                {
                    completion.TrySetResult(true);
                }
            };
            controller.TransferProgressChanged += (_, progress) => transferProgress.Add(progress);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));

            DesktopRunProgressSnapshot[] runSnapshots;
            lock (runProgress)
            {
                runSnapshots = [.. runProgress];
            }

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Syncing"));
                Assert.That(runSnapshots, Has.Length.EqualTo(101));
                Assert.That(
                    runSnapshots.Select(static progress => progress.Stage),
                    Is.All.EqualTo(SyncRunProgressStage.DehydratingCloudFiles));
                Assert.That(runSnapshots.Select(static progress => progress.FilesTotal), Is.All.EqualTo(1000));
                Assert.That(
                    runSnapshots.Select(static progress => progress.FilesCompleted),
                    Is.Ordered.Ascending);
                Assert.That(runSnapshots[^1].IsCompleted, Is.True);
                Assert.That(runSnapshots[^1].FilesCompleted, Is.EqualTo(1000));
                Assert.That(
                    runSnapshots.Where(static progress => !string.IsNullOrWhiteSpace(progress.CurrentPath))
                        .Select(static progress => progress.CurrentPath)
                        .Distinct()
                        .ToArray(),
                    Has.Length.EqualTo(50));
                Assert.That(transferProgress, Is.Empty);
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSyncingPairForHighPressureStartingScenario()
        {
            using VisualSmokeShellController controller =
                VisualSmokeShellController.Create(DesktopVisualSmokeScenario.HighPressureStarting);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.True);
                Assert.That(snapshot.SyncPairs, Has.Count.EqualTo(2));
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Syncing"));
                Assert.That(snapshot.SyncPairs[0].LastError, Is.Null);
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSyncingPairForVirtualFilesSeedingScenario()
        {
            using VisualSmokeShellController controller =
                VisualSmokeShellController.Create(DesktopVisualSmokeScenario.VirtualFilesSeeding);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.True);
                Assert.That(snapshot.SyncPairs, Has.Count.EqualTo(2));
                Assert.That(snapshot.SyncPairs[0].Status, Is.EqualTo("Syncing"));
                Assert.That(snapshot.SyncPairs[0].Mode, Is.EqualTo(SyncPairMode.WindowsVirtualFiles));
                Assert.That(snapshot.SyncPairs[0].LastError, Is.Null);
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSignedInEmptyDashboardForAddFolderScenario()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.AddFolder);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.True);
                Assert.That(snapshot.SyncPairs, Is.Empty);
                Assert.That(snapshot.AccountName, Is.EqualTo("qa@cottoncloud.dev"));
            });
        }

        [Test]
        public async Task ListRemoteFoldersAsync_ReturnsLargeListForManyRemoteFoldersScenario()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.AddFolderManyRemoteFolders);

            DesktopRemoteFolderListSnapshot folders = await controller.ListRemoteFoldersAsync("/");

            Assert.Multiple(() =>
            {
                Assert.That(folders.CurrentPath, Is.EqualTo("/"));
                Assert.That(folders.Folders, Has.Count.EqualTo(250));
                Assert.That(folders.Folders[0].Name, Is.EqualTo("Project archive 001"));
                Assert.That(folders.Folders[^1].Name, Is.EqualTo("Project archive 250"));
            });
        }

        [Test]
        public async Task ListRemoteFoldersAsync_TracksRequestedChildPathForNavigationSmoke()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.AddFolder);

            DesktopRemoteFolderListSnapshot folders = await controller.ListRemoteFoldersAsync("Documents");

            Assert.Multiple(() =>
            {
                Assert.That(folders.CurrentPath, Is.EqualTo("/Documents"));
                Assert.That(folders.Folders, Is.Empty);
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSignedInEmptyDashboardForEmptyDashboardScenario()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.EmptyDashboard);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.True);
                Assert.That(snapshot.SyncPairs, Is.Empty);
                Assert.That(snapshot.AccountName, Is.EqualTo("qa@cottoncloud.dev"));
            });
        }

        [Test]
        public async Task LoadAsync_ReturnsSignedOutSetupSnapshotForSignInErrorScenario()
        {
            using VisualSmokeShellController controller = VisualSmokeShellController.Create(DesktopVisualSmokeScenario.SignInError);

            DesktopShellSnapshot snapshot = await controller.LoadAsync();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.IsSignedIn, Is.False);
                Assert.That(snapshot.SyncPairs, Is.Empty);
                Assert.That(snapshot.ServerUrl, Is.EqualTo(new Uri("https://app.cottoncloud.dev/")));
                Assert.That(snapshot.RememberedUsername, Is.EqualTo("qa@cottoncloud.dev"));
            });
        }
    }
}
