using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public class WindowsCloudFilesPathGuardTests
    {
        [Test]
        public void EnsureNoForeignReparsePointDescendant_AllowsSegmentStartingWithTwoDots()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-path-guard-" + Guid.NewGuid().ToString("N"));
            string child = Path.Combine(root, "..foo");
            Directory.CreateDirectory(child);
            try
            {
                WindowsCloudFilesPathGuard guard = new(_ => false, _ => false);

                Assert.DoesNotThrow(() => guard.EnsureNoForeignReparsePointDescendant(root, child));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Test]
        public void EnsureNoForeignReparsePointDescendant_RejectsParentSegment()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-path-guard-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                WindowsCloudFilesPathGuard guard = new(_ => false, _ => false);
                string outside = Path.GetFullPath(Path.Combine(root, "..", "outside"));

                Assert.That(
                    () => guard.EnsureNoForeignReparsePointDescendant(root, outside),
                    Throws.TypeOf<InvalidOperationException>());
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Test]
        public void EnsureNoForeignReparsePointDescendant_AllowsExistingChildOfFilesystemRoot()
        {
            string root = Path.GetPathRoot(Path.GetTempPath())!;
            string child = Path.GetFullPath(Path.GetTempPath());
            List<string> visited = [];
            WindowsCloudFilesPathGuard guard = new(
                path =>
                {
                    visited.Add(path);
                    return false;
                },
                _ => false);

            Assert.DoesNotThrow(() => guard.EnsureNoForeignReparsePointDescendant(root, child));
            Assert.That(visited, Does.Contain(Path.TrimEndingDirectorySeparator(child)));
        }
    }
}
