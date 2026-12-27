using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public class WindowsCloudFilesPlaceholderFactoryPathTests
    {
        [Test]
        public void ResolvePlaceholderPath_AllowsFileUnderFilesystemRoot()
        {
            string root = Path.GetPathRoot(Path.GetTempPath())!;
            string tempDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            string relativePath = Path.GetRelativePath(
                    root,
                    Path.Combine(tempDirectory, "cotton-placeholder.txt"))
                .Replace(Path.DirectorySeparatorChar, '/')
                .Replace(Path.AltDirectorySeparatorChar, '/');

            PlaceholderPath result = WindowsCloudFilesPlaceholderFactory.ResolvePlaceholderPath(root, relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(result.BaseDirectoryPath, Is.EqualTo(tempDirectory));
                Assert.That(result.RelativeFileName, Is.EqualTo("cotton-placeholder.txt"));
            });
        }
    }
}
