// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.ViewModels;

namespace Cotton.Sync.Desktop.Tests.ViewModels
{
    public partial class ShellViewModelSyncPairCommandTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task TransferSequence_PreservesWorkPresentationBetweenFiles(bool queued)
        {
            Guid pairId = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pairId, "Cloud", "Idle")));
            QueuedDesktopUiDispatcher dispatcher = new();
            using ShellViewModel viewModel = CreateViewModel(controller, uiDispatcher: queued ? dispatcher : null);
            await viewModel.InitializeAsync();
            controller.ReportStatus(new([new(pairId, "Syncing", null)]));
            dispatcher.DrainAll();
            SyncPairRowViewModel row = viewModel.SyncPairs.Single();
            DateTime started = DateTime.UtcNow;
            List<bool> cardVisibility = [];
            List<bool> rowVisibility = [];
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(viewModel.HasCurrentWorkProgress))
                {
                    cardVisibility.Add(viewModel.HasCurrentWorkProgress);
                }
            };
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(row.HasCurrentProgress))
                {
                    rowVisibility.Add(row.HasCurrentProgress);
                }
            };
            for (int index = 0; index < 50; index++)
            {
                DesktopTransferProgressSnapshot transfer = new(
                    pairId, SyncTransferDirection.Download, $"photo-{index}.jpg", 0, 4096, false,
                    started.AddMilliseconds(index * 200));
                controller.ReportTransferProgress(transfer);
                dispatcher.DrainAll();
                controller.ReportTransferProgress(transfer with { TransferredBytes = 4096, IsCompleted = true, OccurredAtUtc = transfer.OccurredAtUtc.AddMilliseconds(100) });
                dispatcher.DrainAll();
                Assert.Multiple(() =>
                {
                    Assert.That(viewModel.HasCurrentTransfer, Is.False);
                    Assert.That(viewModel.HasCurrentWorkProgress, Is.True);
                    Assert.That(viewModel.IsStatusCardVisible, Is.False);
                    Assert.That(viewModel.CurrentWorkProgressTitle, Is.EqualTo("Cloud: Syncing"));
                    Assert.That(viewModel.CurrentWorkProgressDetails, Is.Empty);
                    Assert.That(viewModel.IsCurrentWorkProgressIndeterminate, Is.True);
                    Assert.That(row.CurrentOperation, Is.EqualTo("Syncing"));
                    Assert.That(row.HasCurrentProgress, Is.True);
                });
            }
            Assert.Multiple(() =>
            {
                Assert.That(cardVisibility, Is.Not.Empty.And.All.True);
                Assert.That(rowVisibility, Does.Not.Contain(false));
            });
            controller.ReportStatus(new([new(pairId, "Idle", null, LastSyncedAtUtc: DateTime.UtcNow)]));
            dispatcher.DrainAll();
            Assert.Multiple(() =>
            {
                Assert.That(viewModel.HasCurrentWorkProgress, Is.False);
                Assert.That(row.HasCurrentProgress, Is.False);
                Assert.That(row.CurrentOperation, Is.Empty);
            });
        }

        [Test]
        public async Task ActionRequired_RemainsVisibleThroughoutBackgroundTransfers()
        {
            Guid pairId = Guid.NewGuid();
            const string error = "Remote delete blocked by mass-delete guard. 677 pending deletes exceed limit 100.";
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pairId, "Cloud", "Idle")));
            using ShellViewModel viewModel = CreateViewModel(controller);
            await viewModel.InitializeAsync();
            List<bool> warningVisibility = [];
            controller.ReportStatus(new([new(pairId, "Error", error)]));
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(viewModel.HasActionRequired))
                {
                    warningVisibility.Add(viewModel.HasActionRequired);
                }
            };
            for (int index = 0; index < 10; index++)
            {
                controller.ReportStatus(new([new(pairId, "Syncing", error)]));
                DesktopTransferProgressSnapshot transfer = new(pairId, SyncTransferDirection.Download,
                    $"photo-{index}.jpg", 128, 256, false, DateTime.UtcNow, 64, TimeSpan.FromSeconds(2));
                controller.ReportTransferProgress(transfer);
                Assert.Multiple(() =>
                {
                    Assert.That(viewModel.DashboardStatusTitle, Is.EqualTo("Action required"));
                    Assert.That(viewModel.DashboardStatusDetails, Does.Contain("677"));
                    Assert.That(viewModel.ShowDashboardProgress, Is.False);
                    Assert.That(viewModel.DashboardWorkDetails, Is.Empty);
                    Assert.That(viewModel.DashboardHeaderDetails, Is.EqualTo("128 B / 256 B · 64 B/s · 2s left"));
                    Assert.That(viewModel.SyncPairs.Single().CurrentOperation, Is.EqualTo($"Downloading photo-{index}.jpg"));
                    Assert.That(viewModel.HeaderStatusText, Is.EqualTo("Action required"));
                });
                controller.ReportTransferProgress(transfer with { TransferredBytes = 256, IsCompleted = true });
                Assert.That(viewModel.DashboardHeaderDetails, Is.Empty);
                controller.ReportStatus(new([new(pairId, "Error", error)]));
            }
            Assert.That(warningVisibility, Does.Not.Contain(false));
            controller.ReportStatus(new([new(pairId, "Idle", null)]));
            Assert.That(viewModel.HasActionRequired, Is.False);
        }

        [TestCase(null, "Finalizing cloud file status")]
        [TestCase(10, "Finalizing cloud file status 3 of 10")]
        public async Task ActionRequired_ShowsFinalizationOnlyOnFolder(
            int? total, string operation)
        {
            Guid pairId = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pairId, "Cloud", "Syncing")));
            using ShellViewModel viewModel = CreateViewModel(controller);
            await viewModel.InitializeAsync();
            const string error = "Remote delete blocked by mass-delete guard. 677 pending deletes exceed limit 100.";
            controller.ReportStatus(new([new(pairId, "Syncing", error)]));
            DateTime started = DateTime.UtcNow;
            controller.ReportRunProgress(new DesktopRunProgressSnapshot(
                pairId, SyncRunProgressStage.FinalizingCloudFiles, 3, total, string.Empty, started,
                false, started.AddSeconds(1), Causes: SyncRunCause.Periodic, IsFull: true));

            SyncPairRowViewModel row = viewModel.SyncPairs.Single();
            Assert.Multiple(() =>
            {
                Assert.That(viewModel.DashboardStatusTitle, Is.EqualTo("Action required"));
                Assert.That(viewModel.DashboardStatusDetails, Is.EqualTo(viewModel.ActionRequiredMessage));
                Assert.That(viewModel.DashboardStatusDetails, Does.Contain("677").And.Not.Contain("Finalizing"));
                Assert.That(viewModel.DashboardWorkDetails, Is.Empty);
                Assert.That(viewModel.DashboardHeaderDetails, Is.Empty);
                Assert.That(viewModel.ShowDashboardProgress, Is.False);
                Assert.That(row.CurrentOperation, Is.EqualTo(operation));
                Assert.That(row.HasCurrentProgress, Is.True);
                Assert.That(row.IsCurrentProgressIndeterminate, Is.EqualTo(!total.HasValue));
            });

            controller.ReportStatus(new([new(pairId, "Syncing", null)]));
            Assert.That(viewModel.ShowDashboardProgress, Is.True);
            Assert.That(viewModel.DashboardWorkDetails, Is.Empty);
            Assert.That(viewModel.DashboardStatusDetails, Is.EqualTo("Cloud"));
        }

        [TestCase("Paused")]
        [TestCase("Disabled")]
        [TestCase("Error")]
        [TestCase("Offline")]
        [TestCase("Waiting")]
        [TestCase("Stopped")]
        public async Task RunningProgress_TerminalStatusImmediatelyEndsWorkPresentation(string status)
        {
            Guid pairId = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pairId, "Cloud", "Syncing")));
            using ShellViewModel viewModel = CreateViewModel(controller);
            await viewModel.InitializeAsync();
            Assert.That(viewModel.HasCurrentWorkProgress, Is.True);
            controller.ReportStatus(new([new(pairId, status, null)]));
            Assert.Multiple(() =>
            {
                Assert.That(viewModel.HasCurrentWorkProgress, Is.False);
                Assert.That(viewModel.SyncPairs.Single().HasCurrentProgress, Is.False);
            });
        }
    }
}
