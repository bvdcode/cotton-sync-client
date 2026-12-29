// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.ViewModels;

namespace Cotton.Sync.Desktop.Tests.ViewModels
{
    public partial class ShellViewModelSyncPairCommandTests
    {
        [Test]
        public async Task KeepRemoteMassDeleteCommand_RequestsRestoreInsteadOfDeletion()
        {
            Guid syncPairId = Guid.NewGuid();
            DesktopSyncStatusSnapshot guardedStatus = new(
            [
                new DesktopSyncPairStatusSnapshot(
                    syncPairId,
                    "Error",
                    "Remote delete blocked by mass-delete guard. 2207 pending deletes exceed limit 100. "
                    + "Plan fingerprint " + RemoteDeletePlanFingerprint + "."),
            ]);
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(syncPairId, "Music", "Error")));
            using ShellViewModel viewModel = CreateViewModel(controller);
            await viewModel.InitializeAsync();
            controller.ReportStatus(guardedStatus);

            Assert.Multiple(() =>
            {
                Assert.That(viewModel.CanApproveRemoteMassDelete, Is.True);
                Assert.That(viewModel.RemoteMassDeleteKeepText, Is.EqualTo("Keep 2,207 files"));
                Assert.That(
                    viewModel.RemoteMassDeleteKeepToolTip,
                    Is.EqualTo("Keep these files in the cloud and restore them on this computer"));
            });

            await ExecuteAsync(viewModel.KeepRemoteMassDeleteCommand);

            Assert.Multiple(() =>
            {
                Assert.That(controller.SyncAllCalls, Is.EqualTo(1));
                Assert.That(controller.LastSyncAllPairId, Is.EqualTo(syncPairId));
                Assert.That(controller.LastRestoreMissingLocalFiles, Is.True);
            });
        }
    }
}
