using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.ViewModels;

namespace Cotton.Sync.Desktop.Tests.ViewModels
{
    public partial class ShellViewModelSyncPairCommandTests
    {
        [Test]
        public async Task Dashboard_OpensWithFoldersAndKeepsRecentActivityOptIn()
        {
            Guid id = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(id, "Documents", "Idle")));
            using ShellViewModel model = CreateViewModel(controller);
            await model.InitializeAsync();

            Assert.That(model.IsFoldersVisible, Is.True);
            Assert.That(model.IsRecentVisible, Is.False);
            Assert.That(model.ShowDashboardStatus, Is.False);
            await ExecuteAsync(model.ToggleFoldersCommand);
            Assert.That(model.IsRecentVisible, Is.True);
            model.ShowFolders();
            Assert.That(model.IsFoldersVisible, Is.True);
            await ExecuteAsync(model.ToggleActivityCommand);
            Assert.That(model.IsActivityVisible && model.IsFoldersVisible, Is.True);
            controller.ReportStatus(new DesktopSyncStatusSnapshot([
                new DesktopSyncPairStatusSnapshot(id, "Error", "Folder unavailable")
            ]));
            Assert.That(model.ShowDashboardStatus, Is.False);
            model.ToggleIssueDetails();
            Assert.That(model.ShowDashboardStatus, Is.True);
            Assert.That(model.IsFoldersVisible, Is.True);
            model.ToggleIssueDetails();
            Assert.That(model.ShowDashboardStatus, Is.False);
        }

        [Test]
        public async Task RecentChanges_WithoutConfiguredFoldersShowsSetup()
        {
            FakeDesktopShellController controller = new(CreateSignedInSnapshot());
            using ShellViewModel model = CreateViewModel(controller);
            await model.InitializeAsync();
            Assert.That(model.IsFoldersVisible, Is.True);
            Assert.That(model.IsRecentVisible, Is.False);
        }

        [Test]
        public async Task RecentChanges_ShowsFileResultsWithoutServiceMessagesAndClearsOnSignOut()
        {
            Guid id = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(id, "Files", "Idle")));
            using ShellViewModel model = CreateViewModel(controller);
            await model.InitializeAsync();
            DateTime now = DateTime.UtcNow;
            controller.ReportActivity(new("Converged", "folder", "Metadata verified", now, id));
            controller.ReportActivity(new("Moved", "Documents/Заметки", "Folder moved", now, id));
            controller.ReportActivity(new("DeletedRemote", "Archive/data.csv", "Removed", now, id));
            controller.ReportActivity(new("DeletedLocal", "Photos/picture.jpg", "Removed", now, id));
            Assert.That(model.RecentChanges.Select(row => row.ResultText), Is.EqualTo(
                new[] { "Removed from device", "Removed from cloud", "Moved or renamed" }));
            Assert.That(model.RecentChanges.Last().ItemName, Is.EqualTo("Заметки"));
            Assert.That(model.RecentChanges.Last().Location, Is.EqualTo("Documents"));
            await ExecuteAsync(model.SignOutCommand);
            Assert.That(model.RecentChanges, Is.Empty);
            Assert.That(model.Activities.Any(row => row.HasPath), Is.False);
        }

        [Test]
        public async Task RecentChanges_ListsUploadedFilesNewestFirst()
        {
            Guid id = Guid.NewGuid();
            FakeDesktopShellController controller = new(CreateSignedInSnapshot(CreatePair(id, "Files", "Idle")));
            using ShellViewModel model = CreateViewModel(controller);
            await model.InitializeAsync();
            DateTime startedAtUtc = new(2026, 6, 3, 10, 15, 0, DateTimeKind.Utc);

            controller.ReportActivity(new DesktopActivitySnapshot(
                "Uploaded",
                "Documents/older.txt",
                "Uploaded Documents/older.txt",
                startedAtUtc,
                id));
            controller.ReportActivity(new DesktopActivitySnapshot(
                "Uploaded",
                "Documents/newer.txt",
                "Uploaded Documents/newer.txt",
                startedAtUtc.AddMinutes(5),
                id));

            Assert.That(model.RecentChanges.Select(row => row.ItemName), Is.EqualTo(new[] { "newer.txt", "older.txt" }));
        }
    }
}
