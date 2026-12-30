// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;

namespace Cotton.Sync.Tests.Local
{
    [Platform("Win")]
    public class AtomicLocalFileSyncWriterBusyTests
    {
        private string _root = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "cotton-busy-writer", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "Docs"));
            File.WriteAllText(Path.Combine(_root, "Docs", "open.txt"), "open");
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_root, recursive: true);
        }

        [Test]
        public async Task RelocatingOperations_ReportOpenFileAsUnavailable()
        {
            AtomicLocalFileSyncWriter writer = new();
            LocalFileSnapshot snapshot = (await new LocalFileScanner().ScanAsync(_root)).Single();
            using (FileStream open = new(Path.Combine(_root, "Docs", "open.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Multiple(() =>
                {
                    AssertUnavailable(() => writer.MoveFileAsync(_root, "Docs/open.txt", "moved.txt"));
                    AssertUnavailable(() => writer.DeleteFileAsync(_root, "Docs/open.txt", snapshot));
                    AssertUnavailable(() => writer.MoveDirectoryAsync(_root, "Docs", "Archive"));
                    AssertUnavailable(() => writer.DeleteDirectoryAsync(_root, "Docs"));
                });
            }

            string deletedRoot = Path.Combine(_root, ".cotton-sync", "deleted");
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, "Docs", "open.txt")), Is.EqualTo("open"));
                Assert.That(Directory.Exists(Path.Combine(_root, "Archive")), Is.False);
                Assert.That(!Directory.Exists(deletedRoot) || !Directory.EnumerateFileSystemEntries(deletedRoot).Any(), Is.True);
            });
            await writer.MoveDirectoryAsync(_root, "Docs", "Archive");
            Assert.That(await File.ReadAllTextAsync(Path.Combine(_root, "Archive", "open.txt")), Is.EqualTo("open"));
        }

        private static void AssertUnavailable(Func<Task> operation)
        {
            LocalFileUnavailableException? exception = Assert.ThrowsAsync<LocalFileUnavailableException>(operation);
            Assert.That(exception?.RequiresExclusiveAccess, Is.False);
        }
    }
}
