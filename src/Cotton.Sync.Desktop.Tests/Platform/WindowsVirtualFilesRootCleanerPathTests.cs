using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public class WindowsVirtualFilesRootCleanerPathTests
    {
        [Test]
        public void EvaluateBeforeUnregister_AllowsKnownPlaceholderWithTwoDotPrefix()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-root-cleaner-" + Guid.NewGuid().ToString("N"));
            string placeholder = Path.Combine(root, "..foo");
            Directory.CreateDirectory(root);
            File.WriteAllText(placeholder, "placeholder");
            try
            {
                SyncPairSettings syncPair = new()
                {
                    Id = Guid.NewGuid(),
                    DisplayName = "Documents",
                    LocalRootPath = root,
                    RemoteDisplayPath = "/Documents",
                    RemoteRootNodeId = Guid.NewGuid(),
                    IsEnabled = true,
                    Mode = SyncPairMode.WindowsVirtualFiles,
                    CreatedAtUtc = new DateTime(2026, 06, 16, 10, 00, 00, DateTimeKind.Utc),
                    UpdatedAtUtc = new DateTime(2026, 06, 16, 10, 00, 00, DateTimeKind.Utc),
                };
                WindowsVirtualFilesRootSafetyPolicy safetyPolicy = new(
                    getSpecialFolderPath: _ => string.Empty,
                    getCurrentDirectory: () => Path.GetPathRoot(Path.GetTempPath())!);
                WindowsVirtualFilesRootCleaner cleaner = new(
                    safetyPolicy,
                    knownCloudFilesRelativePaths: ["..foo"]);

                WindowsVirtualFilesRootCleanupDecision decision = cleaner.EvaluateBeforeUnregister(syncPair);

                Assert.That(decision.ShouldRemoveRoot, Is.True, decision.Reason);
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
