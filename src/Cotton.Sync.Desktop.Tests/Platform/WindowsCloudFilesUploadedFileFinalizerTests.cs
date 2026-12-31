// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.Local;
using System.Security.Cryptography;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public class WindowsCloudFilesUploadedFileFinalizerTests
    {
        private const int HResultFileSystemLimitation = unchecked((int)0x80070299);
        private const int HResultAccessDenied = unchecked((int)0x80070005);
        private const string RelativePath = "Library/Lessons/video.mp4";
        private static readonly DateTime LastWriteUtc = new(2026, 6, 16, 10, 6, 0, DateTimeKind.Utc);
        private readonly List<string> _hashesAtConversion = [];
        private readonly Queue<int> _refusals = new();
        private byte[] _content = [];
        private string _root = string.Empty;
        private string _filePath = string.Empty;

        [SetUp]
        public async Task SetUpAsync()
        {
            _hashesAtConversion.Clear();
            _refusals.Clear();
            _content = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
            _root = Path.Combine(Path.GetTempPath(), "cotton-upload-finalizer-" + Guid.NewGuid().ToString("N"));
            _filePath = Path.Combine(_root, "Library", "Lessons", "video.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            await File.WriteAllBytesAsync(_filePath, _content);
            File.SetLastWriteTimeUtc(_filePath, LastWriteUtc);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_root, recursive: true);
        }

        [Test]
        public async Task FinalizeAsync_RewritesRefusedFileAndConvertsTheCopy()
        {
            _refusals.Enqueue(HResultFileSystemLimitation);
            WindowsCloudFilesDiagnostics diagnostics = new();

            WindowsCloudFilesUploadedFileFinalizationResult result = await FinalizeAsync(CreateFinalizer(diagnostics));

            await AssertOriginalContentAsync();
            Assert.Multiple(() =>
            {
                Assert.That(result.IsFinalized, Is.True);
                Assert.That(_hashesAtConversion, Is.EqualTo(new[] { Hash(_content), Hash(_content) }));
                Assert.That(diagnostics.Snapshot().Single().Status, Is.EqualTo("retrying"));
                Assert.That(diagnostics.Snapshot().Single().HResult, Is.EqualTo(HResultFileSystemLimitation));
            });
        }

        [Test]
        public async Task FinalizeAsync_RewritesTheSameVersionOnlyOnce()
        {
            CountingWriter writer = new();
            WindowsCloudFilesUploadedFileFinalizer finalizer = CreateFinalizer(writer: writer);
            for (int index = 0; index < 3; index++)
            {
                _refusals.Enqueue(HResultFileSystemLimitation);
            }

            Assert.ThrowsAsync<WindowsCloudFilesNativeException>(() => FinalizeAsync(finalizer));
            Assert.ThrowsAsync<WindowsCloudFilesNativeException>(() => FinalizeAsync(finalizer));

            await AssertOriginalContentAsync();
            Assert.Multiple(() =>
            {
                Assert.That(writer.WriteCount, Is.EqualTo(1));
                Assert.That(_hashesAtConversion, Has.Count.EqualTo(3));
            });
        }

        [Test]
        public async Task FinalizeAsync_LeavesFileUntouchedWhileAnotherProgramUsesIt()
        {
            CountingWriter writer = new();
            WindowsCloudFilesUploadedFileFinalizer finalizer = CreateFinalizer(writer: writer);
            _refusals.Enqueue(HResultFileSystemLimitation);
            _refusals.Enqueue(HResultFileSystemLimitation);
            await using (FileStream reader = new(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsAsync<IOException>(() => FinalizeAsync(finalizer));
                Assert.That(writer.WriteCount, Is.Zero);
            }

            WindowsCloudFilesUploadedFileFinalizationResult result = await FinalizeAsync(finalizer);

            await AssertOriginalContentAsync();
            Assert.Multiple(() =>
            {
                Assert.That(result.IsFinalized, Is.True);
                Assert.That(writer.WriteCount, Is.EqualTo(1));
            });
        }

        [TestCase(HResultFileSystemLimitation, WindowsCloudFilesUploadedFileFinalizationMode.UpdateExistingPlaceholder, long.MaxValue)]
        [TestCase(HResultFileSystemLimitation, WindowsCloudFilesUploadedFileFinalizationMode.ConvertRegularFile, 1024L)]
        [TestCase(HResultAccessDenied, WindowsCloudFilesUploadedFileFinalizationMode.ConvertRegularFile, long.MaxValue)]
        public async Task FinalizeAsync_ReportsFailureWithoutRewriting(
            int hresult, object mode, long availableBytes)
        {
            CountingWriter writer = new();
            _refusals.Enqueue(hresult);

            WindowsCloudFilesNativeException? exception = Assert.ThrowsAsync<WindowsCloudFilesNativeException>(
                () => FinalizeAsync(
                    CreateFinalizer(writer: writer, availableBytes: availableBytes),
                    (WindowsCloudFilesUploadedFileFinalizationMode)mode));

            await AssertOriginalContentAsync();
            Assert.Multiple(() =>
            {
                Assert.That(exception?.HResult, Is.EqualTo(hresult));
                Assert.That(writer.WriteCount, Is.Zero);
            });
        }

        [Test]
        public async Task FinalizeAsync_KeepsOriginalWhenItsContentIsNoLongerTheUploadedOne()
        {
            _refusals.Enqueue(HResultFileSystemLimitation);
            string uploadedHash = Hash(_content);
            _content[^1] ^= 0xff;
            await File.WriteAllBytesAsync(_filePath, _content);
            File.SetLastWriteTimeUtc(_filePath, LastWriteUtc);

            Assert.ThrowsAsync<IOException>(() => FinalizeAsync(CreateFinalizer(), expectedHash: uploadedHash));

            await AssertOriginalContentAsync();
        }

        private WindowsCloudFilesUploadedFileFinalizer CreateFinalizer(
            WindowsCloudFilesDiagnostics? diagnostics = null,
            ILocalFileSyncWriter? writer = null,
            long availableBytes = long.MaxValue)
        {
            return new WindowsCloudFilesUploadedFileFinalizer(
                ConvertAsync,
                diagnostics ?? new WindowsCloudFilesDiagnostics(),
                writer ?? new AtomicLocalFileSyncWriter(),
                _ => availableBytes);
        }

        private Task<WindowsCloudFilesUploadedFileFinalizationResult> FinalizeAsync(
            WindowsCloudFilesUploadedFileFinalizer finalizer,
            WindowsCloudFilesUploadedFileFinalizationMode mode = WindowsCloudFilesUploadedFileFinalizationMode.ConvertRegularFile,
            string? expectedHash = null)
        {
            WindowsCloudFilesNativePlaceholder placeholder = new(
                Path.GetDirectoryName(_filePath)!, Path.GetFileName(_filePath), [1], _content.Length, LastWriteUtc, LastWriteUtc);
            WindowsCloudFilesUploadedFileFinalizationRequest request = new(
                placeholder, expectedHash ?? Hash(_content), _content.Length, LastWriteUtc, mode);
            return finalizer.FinalizeAsync(
                "pair", _root, new WindowsCloudFilesUploadFinalizationPreparation(RelativePath, _filePath, [1], request),
                CancellationToken.None);
        }

        private async Task<WindowsCloudFilesUploadedFileFinalizationResult> ConvertAsync(
            WindowsCloudFilesUploadedFileFinalizationRequest request, CancellationToken cancellationToken)
        {
            _hashesAtConversion.Add(Hash(await File.ReadAllBytesAsync(_filePath, cancellationToken)));
            if (_refusals.TryDequeue(out int hresult))
            {
                throw new WindowsCloudFilesNativeException("CfConvertToPlaceholder", hresult);
            }

            return new WindowsCloudFilesUploadedFileFinalizationResult(
                IsFinalized: true, request.ExpectedSizeBytes, request.ExpectedLastWriteUtc);
        }

        private async Task AssertOriginalContentAsync()
        {
            byte[] actual = await File.ReadAllBytesAsync(_filePath);
            string preservedVersions = Path.Combine(_root, SyncMetadataDirectory.Name, "deleted") + Path.DirectorySeparatorChar;
            string[] copies =
            [
                .. Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
                    .Where(file => file != _filePath && new FileInfo(file).Length > 1024)
                    .Where(file => OperatingSystem.IsWindows() || !file.StartsWith(preservedVersions, StringComparison.Ordinal)),
            ];
            Assert.Multiple(() =>
            {
                Assert.That(Hash(actual), Is.EqualTo(Hash(_content)));
                Assert.That(File.GetLastWriteTimeUtc(_filePath), Is.EqualTo(LastWriteUtc));
                Assert.That(copies, Is.Empty);
            });
        }

        private static string Hash(byte[] content)
        {
            return Convert.ToHexStringLower(SHA256.HashData(content));
        }

        private class CountingWriter : AtomicLocalFileSyncWriter, ILocalFileSyncWriter
        {
            public int WriteCount { get; private set; }

            Task<LocalFileWriteResult> ILocalFileSyncWriter.WriteFileAsync(
                string rootPath,
                string relativePath,
                Func<Stream, CancellationToken, Task> writeContentAsync,
                DateTime? lastWriteUtc,
                string? expectedLocalContentHash,
                CancellationToken cancellationToken)
            {
                WriteCount++;
                return WriteFileAsync(
                    rootPath, relativePath, writeContentAsync, lastWriteUtc, expectedLocalContentHash, cancellationToken);
            }
        }
    }
}
