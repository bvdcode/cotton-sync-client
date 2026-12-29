// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Security.Cryptography;
using System.Text;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests.Local
{
    public class LocalFileScannerUnicodeMatrixTests
    {
        private string _root = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "cotton-unicode-scan", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        [TestCase("Документы/книга.txt")]
        [TestCase("العربية/ملف.txt")]
        [TestCase("設計/資料.txt")]
        [TestCase("Emoji/📚-notes.txt")]
        [TestCase("Cafe\u0301/composed-by-normalization.txt")]
        public async Task ScanAsync_PreservesUnicodeNamesAndNormalizesRelativePaths(string relativePath)
        {
            const string content = "unicode scanner content";
            string fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllTextAsync(fullPath, content);

            LocalFileScanner scanner = new LocalFileScanner();
            IReadOnlyList<LocalFileSnapshot> files = await scanner.ScanAsync(_root);

            string expectedPath = SyncPath.Normalize(relativePath);
            LocalFileSnapshot file = files.Single();
            Assert.Multiple(() =>
            {
                Assert.That(file.RelativePath, Is.EqualTo(expectedPath));
                Assert.That(file.ContentHash, Is.EqualTo(Hash(content)));
                Assert.That(file.SizeBytes, Is.EqualTo(Encoding.UTF8.GetByteCount(content)));
                Assert.That(SyncPath.ToKey(file.RelativePath), Is.EqualTo(SyncPath.ToKey(expectedPath)));
            });
        }

        private static string Hash(string content)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
    }
}
