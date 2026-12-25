// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.ViewModels;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.ViewModels
{
    public partial class ShellViewModelSyncPairCommandTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task UnconfirmedFolderLocation_ShowsIncompleteWithoutTechnicalInstructionsOrRetry(bool moveConflict)
        {
            Guid pairId = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pairId, "Cloud", "Idle")));
            using ShellViewModel viewModel = CreateViewModel(controller);
            await viewModel.InitializeAsync();
            const string path = "Books/Reference";
            string message = moveConflict
                ? VirtualFileUserFacingCopy.CreateFolderMoveConflictMessage("Library/Books", path)
                : VirtualFileUserFacingCopy.CreateFolderLocationUnconfirmedMessage(path);
            DesktopNotificationTracker tracker = new();
            Dictionary<Guid, string> names = new() { [pairId] = "Cloud" };
            foreach (string status in new[] { "Error", "Scanning", "Syncing", "Error" })
            {
                DesktopSyncStatusSnapshot snapshot = new([new(pairId, status, message)]);
                controller.ReportStatus(snapshot);
                Assert.Multiple(() =>
                {
                    Assert.That(viewModel.DashboardStatusTitle, Is.EqualTo("Sync incomplete"));
                    Assert.That(viewModel.HeaderStatusText, Is.EqualTo("Sync incomplete"));
                    Assert.That(viewModel.DashboardStatusDetails, Does.Contain(path).And.Not.Contain("identity"));
                    if (moveConflict)
                    {
                        Assert.That(viewModel.DashboardStatusDetails, Does.Contain("Library/Books").And.Contain("Folder sync paused"));
                    }
                    Assert.That(viewModel.CurrentProgressText, Does.Not.Contain("Fix"));
                    Assert.That(viewModel.CanRetryActionRequired, Is.False);
                    Assert.That(viewModel.CanApproveRemoteMassDelete, Is.False);
                });
                foreach (DesktopNotificationRequest notification in tracker.Apply(snapshot, names))
                {
                    Assert.That(notification.Title, Is.EqualTo("Sync incomplete"));
                    Assert.That(notification.Message, Does.Not.Contain("Action required"));
                }
            }
            controller.ReportStatus(new([new(pairId, "Idle", null)]));
            Assert.That(viewModel.HasActionRequired, Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task CloudFilesFailure_PreservesFullDetailsWithoutRequestingUserActionDuringOtherTransfers(bool dehydration)
        {
            Guid pairId = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pairId, "Cloud", "Idle")));
            using ShellViewModel viewModel = CreateViewModel(controller);
            await viewModel.InitializeAsync();
            string path = "Lessons/" + new string('a', 200) + "/Видео.mp4";
            string message = dehydration
                ? VirtualFileUserFacingCopy.CreateDehydrationIncompleteMessage([path, "Lessons/second.mp4"])
                : VirtualFileUserFacingCopy.CreateMetadataIncompleteMessage([path, "Lessons/second.mp4"]);
            string title = dehydration ? "Free up space incomplete" : "Sync incomplete";

            foreach (string status in new[] { "Error", "Syncing", "Error" })
            {
                controller.ReportStatus(new([new(pairId, status, message)]));
                Assert.Multiple(() =>
                {
                    Assert.That(viewModel.DashboardStatusTitle, Is.EqualTo(title));
                    Assert.That(viewModel.HeaderStatusText, Is.EqualTo(title));
                    Assert.That(viewModel.DashboardStatusDetails, Is.EqualTo(message));
                    Assert.That(viewModel.CanRetryActionRequired, Is.False);
                    Assert.That(viewModel.CanApproveRemoteMassDelete, Is.False);
                    Assert.That(viewModel.CurrentProgressText, Does.Not.Contain("Fix the issue"));
                });
            }

            DesktopTrayStatus trayStatus = DesktopTrayStatusResolver.FromShellState(
                true, viewModel.HeaderStatusText, viewModel.HasStatusAttention);
            Assert.That(trayStatus.ToolTipText, Does.Contain(title));
            controller.ReportStatus(new([new(pairId, "Idle", null)]));
            Assert.That(viewModel.HasActionRequired, Is.False);
        }
    }
}
