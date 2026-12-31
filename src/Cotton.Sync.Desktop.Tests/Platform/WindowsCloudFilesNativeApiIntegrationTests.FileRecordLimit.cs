// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Security.Cryptography;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesNativeApiIntegrationTests
    {
        [Test]
        [Explicit("Registers a temporary Windows Cloud Files sync root and fills NTFS file records.")]
        public async Task FinalizeUploadedFilePlaceholder_RecoversFilesWithFullNtfsRecords()
        {
            const FileAttributes pinnedAttribute = (FileAttributes)0x00080000;
            const int fileCount = 42;
            string root = Path.Combine(Path.GetTempPath(), "cotton-file-record-" + Guid.NewGuid().ToString("N"));
            string directory = Path.Combine(root, "Library", "Lessons", "Video", "2022");
            Directory.CreateDirectory(directory);
            SyncPairSettings pair = new()
            {
                Id = Guid.NewGuid(),
                DisplayName = "file-record-test",
                LocalRootPath = root,
                RemoteDisplayPath = "/",
                RemoteRootNodeId = Guid.NewGuid(),
                Mode = SyncPairMode.WindowsVirtualFiles,
                IsEnabled = true,
            };
            WindowsCloudFilesNativeApi nativeApi = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(GetShellHelperPath());
            WindowsCloudFilesDiagnostics diagnostics = new();
            WindowsCloudFilesAdapter adapter = new(
                nativeApi: nativeApi, storageProviderRegistrar: registrar, diagnostics: diagnostics);
            registrar.Register(new WindowsStorageProviderSyncRootRegistration(
                pair.Id, root, "file-record-test", Path.Combine(AppContext.BaseDirectory, "Cotton.Sync.Desktop.exe")));
            nativeApi.RegisterSyncRoot(new WindowsCloudFilesNativeSyncRootRegistration(
                root, WindowsCloudFilesAdapter.ProviderName, "file-record-test",
                WindowsCloudFilesProviderMetadata.ProviderGuid,
                WindowsCloudFilesPlaceholderFactory.CreateSyncRootIdentity(pair.Id, pair.RemoteRootNodeId)));
            try
            {
                using WindowsCloudFilesConnection connection = nativeApi.ConnectSyncRoot(
                    new WindowsCloudFilesConnectionRequest(root, new NoopWindowsCloudFilesCallbackHandler()));
                for (int index = 0; index < fileCount; index++)
                {
                    string filePath = Path.Combine(directory, $"Учебное видео с длинным названием для проверки метаданных {index}.mp4");
                    string expectedHash = await CreateFileWithFullRecordAsync(filePath, 9 + (index % 7), index / 7 % 2 == 0);
                    nativeApi.SetPinState(filePath, WindowsCloudFilesPinState.Pinned);
                    FileInfo file = new(filePath);
                    DateTime createdAt = file.CreationTimeUtc;
                    DateTime lastWrite = file.LastWriteTimeUtc;

                    RemoteFilePlaceholderResult result = await adapter.FinalizeUploadedFilePlaceholderAsync(pair, new SyncStateEntry
                    {
                        SyncPairId = pair.Id.ToString("D"),
                        RelativePath = Path.GetRelativePath(root, filePath).Replace('\\', '/'),
                        Kind = SyncEntryKind.File,
                        LocalContentHash = expectedHash,
                        LocalLastWriteUtc = lastWrite,
                        LocalSizeBytes = file.Length,
                        RemoteSizeBytes = file.Length,
                        RemoteNodeId = Guid.NewGuid(),
                        RemoteFileId = Guid.NewGuid(),
                        RemoteFileManifestId = Guid.NewGuid(),
                        RemoteContentHash = expectedHash,
                        SyncedAtUtc = DateTime.UtcNow,
                    });

                    string actualHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(filePath)));
                    Assert.Multiple(() =>
                    {
                        Assert.That(actualHash, Is.EqualTo(expectedHash));
                        Assert.That(nativeApi.GetPlaceholderIdentity(filePath), Is.EqualTo(result.PlaceholderIdentity));
                        Assert.That(nativeApi.GetPlaceholderState(filePath).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.True);
                        Assert.That(File.GetAttributes(filePath).HasFlag(pinnedAttribute), Is.True);
                        Assert.That(File.GetCreationTimeUtc(filePath), Is.EqualTo(createdAt));
                        Assert.That(File.GetLastWriteTimeUtc(filePath), Is.EqualTo(lastWrite));
                    });
                }

                Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(fileCount));
                int rewrittenCount = diagnostics.Snapshot().Count(item => item.Status == "retrying");
                await TestContext.Out.WriteLineAsync($"Rewritten files: {rewrittenCount} of {fileCount}");
                if (rewrittenCount == 0)
                {
                    Assert.Inconclusive("NTFS accepted every prepared file.");
                }
            }
            finally
            {
                nativeApi.UnregisterSyncRoot(root);
                registrar.Unregister(pair.Id, root);
                Directory.Delete(root, recursive: true);
            }
        }

        private static async Task<string> CreateFileWithFullRecordAsync(string filePath, int streamCount, bool streamsFirst)
        {
            const int blockSize = 64 * 1024;
            const int blockCount = 256;
            string fillerPath = Path.Combine(Path.GetTempPath(), "cotton-file-record-filler-" + Guid.NewGuid().ToString("N"));
            byte[] block = RandomNumberGenerator.GetBytes(blockSize);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (streamsFirst)
            {
                await File.WriteAllBytesAsync(filePath, []);
                await AddStreamsAsync(filePath, streamCount);
            }

            await using (FileStream filler = new(
                fillerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                FileOptions.Asynchronous | FileOptions.WriteThrough | FileOptions.DeleteOnClose))
            {
                for (int index = 0; index < blockCount; index++)
                {
                    await using (FileStream writer = new(
                        filePath, FileMode.Append, FileAccess.Write, FileShare.None, 1,
                        FileOptions.Asynchronous | FileOptions.WriteThrough))
                    {
                        await writer.WriteAsync(block);
                    }

                    hash.AppendData(block);
                    await filler.WriteAsync(block);
                }
            }

            if (!streamsFirst)
            {
                await AddStreamsAsync(filePath, streamCount);
            }

            for (int index = 0; index < streamCount; index++)
            {
                File.Delete($"{filePath}:s{index:00}");
            }

            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        private static async Task AddStreamsAsync(string filePath, int streamCount)
        {
            for (int index = 0; index < streamCount; index++)
            {
                await File.WriteAllBytesAsync($"{filePath}:s{index:00}", new byte[24]);
            }
        }
    }
}
