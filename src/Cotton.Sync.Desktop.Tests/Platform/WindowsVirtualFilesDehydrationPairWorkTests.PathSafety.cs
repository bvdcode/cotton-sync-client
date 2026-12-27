using NUnit.Framework;
using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDehydrationPairWorkTests
    {
        [Test]
        public void ResolveFullPath_PreservesFilesystemRoot()
        {
            string root = Path.GetPathRoot(Path.GetTempPath())
                ?? throw new InvalidOperationException("The test environment has no filesystem root.");

            string result = WindowsVirtualFilesDehydrationPairWork.ResolveFullPath(root, "file.txt");

            Assert.That(result, Is.EqualTo(Path.Combine(root, "file.txt")));
        }
    }
}
