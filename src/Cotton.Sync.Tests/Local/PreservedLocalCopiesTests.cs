// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests.Local
{
    public class PreservedLocalCopiesTests
    {
        private static readonly DateTime Now = new(2027, 1, 31, 12, 0, 0, DateTimeKind.Utc);
        private string _root = null!;

        [SetUp]
        public void SetUp()
        {
            _root = Directory.CreateTempSubdirectory("cotton-preserved-").FullName;
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_root, recursive: true);
        }

        [Test]
        public void RemoveExpired_RemovesOnlyCopiesOlderThanTheRetentionPeriod()
        {
            string expired = Preserve(Now - PreservedLocalCopies.RetentionPeriod - TimeSpan.FromMilliseconds(1));
            string kept = Preserve(Now - PreservedLocalCopies.RetentionPeriod);

            PreservedLocalCopies.RemoveExpired(_root, Now, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(expired), Is.False);
                Assert.That(File.Exists(Path.Combine(kept, "Books", "lesson.txt")), Is.True);
            });
        }

        [TestCase("notes")]
        [TestCase("20200101T000000000Z")]
        [TestCase("20200101T000000000Z-notes")]
        [TestCase("20201301T000000000Z-0123456789abcdef0123456789abcdef")]
        public void RemoveExpired_KeepsFoldersWithUnknownNames(string name)
        {
            string folder = Path.Combine(SyncMetadataDirectory.GetPath(_root), "deleted", name);
            Directory.CreateDirectory(folder);

            PreservedLocalCopies.RemoveExpired(_root, Now, CancellationToken.None);

            Assert.That(Directory.Exists(folder), Is.True);
        }

        [Test]
        public void RemoveExpired_AcceptsFolderWithoutPreservedCopies()
        {
            Assert.DoesNotThrow(() => PreservedLocalCopies.RemoveExpired(_root, Now, CancellationToken.None));
            Assert.That(Directory.EnumerateFileSystemEntries(_root), Is.Empty);
        }

        private string Preserve(DateTime preservedAtUtc)
        {
            string path = PreservedLocalCopies.CreateRootPath(_root, preservedAtUtc);
            Directory.CreateDirectory(Path.Combine(path, "Books"));
            File.WriteAllText(Path.Combine(path, "Books", "lesson.txt"), "lesson");
            return path;
        }
    }
}
