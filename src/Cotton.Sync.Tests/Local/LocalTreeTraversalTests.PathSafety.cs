using Cotton.Sync.Local;

namespace Cotton.Sync.Tests
{
    public class LocalTreeTraversalTests
    {
        [Test]
        public void EnsurePathUnderRoot_AllowsChildOfFilesystemRoot()
        {
            string root = Path.GetPathRoot(Path.GetTempPath())
                ?? throw new InvalidOperationException("The test environment has no filesystem root.");
            string child = Path.Combine(root, "cotton-sync-child");

            Assert.DoesNotThrow(() => LocalTreeTraversal.EnsurePathUnderRoot(root, child));
        }
    }
}
