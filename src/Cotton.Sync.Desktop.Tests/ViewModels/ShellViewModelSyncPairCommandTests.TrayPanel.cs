using Avalonia;
using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.ViewModels;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.ViewModels
{
    public partial class ShellViewModelSyncPairCommandTests
    {
        [TestCase(0, 0, 1920, 1032, 1840, 1060, 1.0, 1536, 580)]
        [TestCase(-1920, 0, 1920, 1010, -40, 1020, 1.5, -576, 332)]
        [TestCase(1920, 64, 1200, 900, 1930, 32, 2.0, 1936, 80)]
        [TestCase(0, 0, 640, 480, 630, 510, 2.0, 16, 16)]
        public void TrayPanel_FitsTheClickedMonitorWorkArea(int x, int y, int width, int height,
            int cursorX, int cursorY, double scale, int left, int top)
        {
            PixelRect workArea = new(x, y, width, height);
            PixelRect bounds = MainWindow.GetTrayBounds(workArea, new PixelPoint(cursorX, cursorY), scale);
            Assert.Multiple(() =>
            {
                Assert.That(bounds.X, Is.EqualTo(left));
                Assert.That(bounds.Y, Is.EqualTo(top));
                Assert.That(bounds.Right, Is.LessThan(workArea.Right));
                Assert.That(bounds.Bottom, Is.LessThan(workArea.Bottom));
            });
        }

        [Test]
        public async Task Dashboard_UsesRunTotalsWhileAWarningStaysCollapsedAcrossFileChanges()
        {
            Guid pair = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(pair, "Files", "Idle")));
            using ShellViewModel model = CreateViewModel(controller);
            await model.InitializeAsync();
            string issue = VirtualFileUserFacingCopy.CreateFolderMoveConflictMessage("Library/Books", "Books");
            controller.ReportStatus(new DesktopSyncStatusSnapshot([new(pair, "Error", issue)]));
            Assert.That(model.ShowDashboardStatus, Is.False);
            DateTime start = DateTime.UtcNow;
            for (int i = 1; i < 10; i++)
            {
                controller.ReportRunProgress(new DesktopRunProgressSnapshot(pair, SyncRunProgressStage.ReconcilingFiles,
                    i, 10, $"item-{i}", start, false, start.AddSeconds(i), i * 1000, 10000));
                Assert.That(model.DashboardTransferValue, Is.EqualTo(i * 10));
                Assert.That(model.IsDashboardTransferIndeterminate, Is.False);
                Assert.That(model.IsFoldersVisible, Is.True);
                Assert.That(model.ShowDashboardStatus, Is.False);
            }

            model.ToggleIssueDetails();
            Assert.That(model.ShowDashboardStatus, Is.True);
            Assert.That(model.DashboardStatusDetails, Does.Contain("Library/Books"));
            controller.ReportStatus(new DesktopSyncStatusSnapshot([new(pair, "Idle", null)]));
            Assert.That(model.ShowDashboardStatus, Is.False);
            controller.ReportStatus(new DesktopSyncStatusSnapshot([new(pair, "Error", issue)]));
            Assert.That(model.ShowDashboardStatus, Is.False);
        }
    }
}
