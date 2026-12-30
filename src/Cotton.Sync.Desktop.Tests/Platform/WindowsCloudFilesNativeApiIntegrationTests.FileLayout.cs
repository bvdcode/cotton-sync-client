// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Desktop.Startup;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesNativeApiIntegrationTests
    {
        [TestCase(false, false, 128)]
        [TestCase(true, false, 128)]
        [TestCase(true, true, 128)]
        [TestCase(true, false, 256)]
        [Explicit("Registers a temporary Windows Cloud Files sync root and writes large local files.")]
        public async Task FinalizeUploadedFile_PreservesLargePinnedFile(bool interleaveAllocations, bool optimizeMetadata, int blockCount)
        {
            const FileAttributes pinnedAttribute = (FileAttributes)0x00080000;
            const string fileName = "Учебное видео с длинным названием для проверки метаданных.mp4";
            await TestContext.Out.WriteLineAsync(RuntimeInformation.OSDescription);
            foreach (string systemFile in new[] { "cldapi.dll", "drivers/cldflt.sys", "drivers/ntfs.sys" })
            {
                string version = FileVersionInfo.GetVersionInfo(Path.Combine(Environment.SystemDirectory, systemFile)).FileVersion!;
                await TestContext.Out.WriteLineAsync($"{systemFile}: {version}");
            }

            string root = Path.Combine(Path.GetTempPath(), "cotton-file-layout-" + Guid.NewGuid().ToString("N"));
            string directory = Path.Combine(root, "Library", "Lessons", "Video", "2022");
            string filePath = Path.Combine(directory, fileName);
            string relativePath = Path.GetRelativePath(root, filePath).Replace('\\', '/');
            Guid pairId = Guid.NewGuid();
            Guid rootId = Guid.NewGuid();
            WindowsCloudFilesNativeApi nativeApi = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(GetShellHelperPath());
            Directory.CreateDirectory(directory);
            registrar.Register(new WindowsStorageProviderSyncRootRegistration(
                pairId, root, "file-layout-test", Path.Combine(AppContext.BaseDirectory, "Cotton.Sync.Desktop.exe")));
            nativeApi.RegisterSyncRoot(new WindowsCloudFilesNativeSyncRootRegistration(
                root, WindowsCloudFilesAdapter.ProviderName, "file-layout-test",
                WindowsCloudFilesProviderMetadata.ProviderGuid,
                WindowsCloudFilesPlaceholderFactory.CreateSyncRootIdentity(pairId, rootId)));
            try
            {
                using WindowsCloudFilesConnection connection = nativeApi.ConnectSyncRoot(
                    new WindowsCloudFilesConnectionRequest(root, new NoopWindowsCloudFilesCallbackHandler()));
                string expectedHash = await CreateLargeFileAsync(filePath, interleaveAllocations, blockCount);
                nativeApi.SetPinState(filePath, WindowsCloudFilesPinState.Pinned);
                FileInfo file = new(filePath);
                long size = file.Length;
                DateTime createdAt = file.CreationTimeUtc;
                DateTime lastWrite = file.LastWriteTimeUtc;
                byte[] identity = new WindowsCloudFilesPlaceholderIdentity(
                    WindowsCloudFilesPlaceholderIdentity.CurrentSchema,
                    WindowsCloudFilesAdapter.ProviderId,
                    pairId, rootId, relativePath,
                    Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                    size, expectedHash, "\"file-layout-version\"", lastWrite).ToBytes();
                string layout = await DesktopPowerShellFileReader.ReadAsync(
                    "& fsutil file layout /v $env:COTTON_SYNC_EXTERNAL_READ_PATH; "
                    + "if ($LASTEXITCODE -ne 0) { throw 'Reading the test file layout failed.' }",
                    filePath, TimeSpan.FromSeconds(30), CancellationToken.None);
                await TestContext.Out.WriteLineAsync($"interleaveAllocations={interleaveAllocations}; identityBytes={identity.Length}");
                await TestContext.Out.WriteLineAsync(layout);
                if (interleaveAllocations)
                {
                    Assert.That(layout, Does.Contain("::$ATTRIBUTE_LIST"),
                        "The fragmented fixture must span multiple NTFS file records before conversion.");
                }

                if (blockCount > 128)
                {
                    Match attributeList = Regex.Match(layout, @"::\$ATTRIBUTE_LIST[\s\S]*?\bSize\s*:\s*([\d,]+)");
                    Assert.That(attributeList.Success, Is.True);
                    int attributeListBytes = int.Parse(attributeList.Groups[1].Value,
                        System.Globalization.NumberStyles.AllowThousands,
                        System.Globalization.CultureInfo.InvariantCulture);
                    Assert.That(attributeListBytes, Is.GreaterThanOrEqualTo(160),
                        "The file must retain more than four entries in its NTFS attribute list before conversion.");
                }

                Assert.Multiple(() =>
                {
                    Assert.That(file.Attributes.HasFlag(pinnedAttribute), Is.True);
                    Assert.That(file.Attributes.HasFlag(FileAttributes.SparseFile), Is.False);
                    Assert.That(file.Attributes.HasFlag(FileAttributes.ReparsePoint), Is.False);
                });

                if (optimizeMetadata)
                {
                    string optimization = await DesktopPowerShellFileReader.ReadAsync(
                        "& fsutil file optimizemetadata /A $env:COTTON_SYNC_EXTERNAL_READ_PATH; "
                        + "if ($LASTEXITCODE -ne 0) { throw 'Optimizing the test file metadata failed.' }",
                        filePath, TimeSpan.FromSeconds(30), CancellationToken.None);
                    await TestContext.Out.WriteLineAsync(optimization);
                }

                WindowsCloudFilesUploadedFileFinalizationResult result = await nativeApi.FinalizeUploadedFileAsync(
                    new WindowsCloudFilesUploadedFileFinalizationRequest(
                        new WindowsCloudFilesNativePlaceholder(directory, fileName, identity, size, createdAt, lastWrite),
                        expectedHash, size, lastWrite, WindowsCloudFilesUploadedFileFinalizationMode.ConvertRegularFile));
                await using FileStream reader = File.OpenRead(filePath);
                string actualHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(reader));
                Assert.Multiple(() =>
                {
                    Assert.That(result.IsFinalized, Is.True);
                    Assert.That(actualHash, Is.EqualTo(expectedHash));
                    Assert.That(reader.Length, Is.EqualTo(size));
                    Assert.That(nativeApi.GetPlaceholderIdentity(filePath), Is.EqualTo(identity));
                    Assert.That(nativeApi.GetPlaceholderState(filePath).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.True);
                    Assert.That(File.GetAttributes(filePath).HasFlag(pinnedAttribute), Is.True);
                    Assert.That(File.GetCreationTimeUtc(filePath), Is.EqualTo(createdAt));
                    Assert.That(File.GetLastWriteTimeUtc(filePath), Is.EqualTo(lastWrite));
                });
            }
            finally
            {
                nativeApi.UnregisterSyncRoot(root);
                registrar.Unregister(pairId, root);
                Directory.Delete(root, recursive: true);
            }
        }

        private static async Task<string> CreateLargeFileAsync(string filePath, bool interleaveAllocations, int blockCount)
        {
            const int blockSize = 4 * 1024 * 1024;
            byte[] block = RandomNumberGenerator.GetBytes(blockSize);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int index = 0; index < blockCount; index++)
            {
                await using (FileStream writer = new(filePath, new FileStreamOptions
                {
                    Mode = FileMode.Append,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 1,
                    Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
                }))
                {
                    await writer.WriteAsync(block);
                    await writer.FlushAsync();
                }

                hash.AppendData(block);
                if (interleaveAllocations)
                {
                    await File.WriteAllBytesAsync(filePath + ".allocation-" + index, block);
                }
            }

            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
    }
}
