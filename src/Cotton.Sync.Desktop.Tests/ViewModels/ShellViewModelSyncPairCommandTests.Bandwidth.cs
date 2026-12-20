// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Preferences;
using Cotton.Sync.Desktop.ViewModels;

namespace Cotton.Sync.Desktop.Tests.ViewModels
{
    public partial class ShellViewModelSyncPairCommandTests
    {
        [Test]
        public async Task Bandwidth_RestoresAndRetainsManualLimitsAcrossModeChanges()
        {
            FakeDesktopShellController controller = new(CreateSignedInSnapshot() with
            {
                Bandwidth = new BandwidthPreferences(BandwidthMode.Manual, 350, 15),
            });
            using ShellViewModel viewModel = CreateViewModel(controller);
            await viewModel.InitializeAsync();
            Assert.Multiple(() =>
            {
                Assert.That(viewModel.IsManualBandwidth, Is.True);
                Assert.That(viewModel.DownloadLimitMbps, Is.EqualTo(350));
                Assert.That(viewModel.UploadLimitMbps, Is.EqualTo(15));
                Assert.That(controller.SavedBandwidth, Is.Null);
            });

            viewModel.DownloadLimitMbps = 250;
            viewModel.UploadLimitMbps = 8;
            viewModel.UploadLimitMbps = null;
            viewModel.BandwidthModeIndex = (int)BandwidthMode.Unlimited;
            Assert.That(viewModel.IsManualBandwidth, Is.False);
            Assert.That(controller.SavedBandwidth, Is.EqualTo(new BandwidthPreferences(BandwidthMode.Unlimited, 250, 8)));

            viewModel.BandwidthModeIndex = (int)BandwidthMode.Adaptive;
            viewModel.BandwidthModeIndex = -1;
            Assert.That(controller.SavedBandwidth, Is.EqualTo(new BandwidthPreferences(BandwidthMode.Adaptive, 250, 8)));
        }
    }
}
