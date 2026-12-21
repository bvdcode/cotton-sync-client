// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.ViewModels;

namespace Cotton.Sync.Desktop.Tests.ViewModels
{
    public partial class ShellViewModelSyncPairCommandTests
    {
        [TestCase(false, 4, 99)]
        [TestCase(true, 20, 80)]
        public async Task InterleavedDownloads_LimitUpdatesPerTransfer(bool drainEachRound, int expectedUpdates, int percent)
        {
            Guid pair = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(
                CreatePair(pair, "Cloud", "Syncing", mode: SyncPairMode.WindowsVirtualFiles)));
            QueuedDesktopUiDispatcher dispatcher = new();
            using ShellViewModel model = CreateViewModel(controller, uiDispatcher: dispatcher);
            await model.InitializeAsync();
            dispatcher.DrainAll();
            int updates = 0;
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.CurrentWorkProgressValue))
                {
                    updates++;
                }
            };
            DateTime start = DateTime.UtcNow;
            for (int sample = 0; sample < 100; sample++)
            {
                for (int file = 0; file < 4; file++)
                {
                    controller.ReportTransferProgress(new DesktopTransferProgressSnapshot(
                        pair, SyncTransferDirection.Download, $"file-{file}", sample, 100, false,
                        start.AddMilliseconds(sample * 5)));
                }
                if (drainEachRound)
                {
                    dispatcher.DrainAll();
                }
            }

            dispatcher.DrainAll();
            Assert.Multiple(() =>
            {
                Assert.That(updates, Is.EqualTo(expectedUpdates));
                Assert.That(model.CurrentWorkProgressTitle, Is.EqualTo("Cloud: Downloading 4 files"));
                Assert.That(model.CurrentWorkProgressValue, Is.EqualTo(percent).Within(0.01));
            });
        }

        [Test]
        public async Task InterleavedDownloads_KeepCompletionAndImmediateRestartInOrder()
        {
            Guid pair = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pair, "Cloud", "Syncing")));
            QueuedDesktopUiDispatcher dispatcher = new();
            using ShellViewModel model = CreateViewModel(controller, uiDispatcher: dispatcher);
            await model.InitializeAsync();
            DateTime start = DateTime.UtcNow;
            DesktopTransferProgressSnapshot first = new(pair, SyncTransferDirection.Download, "first.txt", 30, 100, false, start);
            DesktopTransferProgressSnapshot second = first with { RelativePath = "second.txt" };
            controller.ReportTransferProgress(first);
            controller.ReportTransferProgress(second);
            dispatcher.DrainAll();

            controller.ReportTransferProgress(first with { IsCompleted = true, OccurredAtUtc = start.AddMilliseconds(1) });
            controller.ReportTransferProgress(second with { IsCompleted = true, OccurredAtUtc = start.AddMilliseconds(2) });
            controller.ReportTransferProgress(first with { TransferredBytes = 1, OccurredAtUtc = start.AddMilliseconds(3) });
            dispatcher.DrainAll();

            Assert.That(model.CurrentWorkProgressTitle, Is.EqualTo("Cloud: Downloading first.txt"));
            Assert.That(model.CurrentWorkProgressValue, Is.EqualTo(1).Within(0.01));
        }
    }
}
