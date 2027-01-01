// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesNativeApiIntegrationTests
    {
        [Test]
        [Explicit("Registers a temporary Windows Cloud Files sync root.")]
        public async Task ScanTreeMetadataLookups_ReportsCurrentCloudAndLocalFiles()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-cloud-files-scan-" + Guid.NewGuid().ToString("N"));
            Guid pairId = Guid.NewGuid();
            Guid rootId = Guid.NewGuid();
            DateTime timestamp = DateTime.UtcNow.AddHours(-2);
            WindowsCloudFilesNativeApi nativeApi = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(GetShellHelperPath());
            WindowsCloudFilesAdapter adapter = new(nativeApi: nativeApi, storageProviderRegistrar: registrar);
            Directory.CreateDirectory(root);
            NodeFileManifestDto remoteFile = new()
            {
                Id = Guid.NewGuid(), NodeId = rootId, FileManifestId = Guid.NewGuid(), Name = "cloud.bin",
                SizeBytes = 12, ContentHash = "first-content", ETag = "first-version", CreatedAt = timestamp, UpdatedAt = timestamp,
            };
            RemoteFilePlaceholderRequest request = new(pairId.ToString("D"), root, rootId, "cloud.bin", remoteFile);
            LocalFileScanner scanner = new();
            try
            {
                using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(
                    new SyncPairSettings
                    {
                        Id = pairId, LocalRootPath = root, RemoteRootNodeId = rootId,
                        Mode = SyncPairMode.WindowsVirtualFiles, IsEnabled = true,
                    }, new NoopWindowsCloudFilesCallbackHandler());
                adapter.CreateFilePlaceholder(request);
                await File.WriteAllTextAsync(Path.Combine(root, "local.txt"), "local");

                LocalTreeLookupSnapshot first = await scanner.ScanTreeMetadataLookupsAsync(root, progress: null);
                AssertMatchesDisk(first, root, expectedCloudSize: 12);

                remoteFile.FileManifestId = Guid.NewGuid();
                remoteFile.SizeBytes = 34_567;
                remoteFile.ContentHash = "second-content";
                remoteFile.ETag = "second-version";
                remoteFile.UpdatedAt = timestamp.AddHours(1);
                adapter.CreateFilePlaceholder(request);

                LocalTreeLookupSnapshot second = await scanner.ScanTreeMetadataLookupsAsync(root, progress: null);
                AssertMatchesDisk(second, root, expectedCloudSize: 34_567);

                string cloudPath = Path.Combine(root, "cloud.bin");
                Assert.That(new WindowsPinnedFileListing().MayBePinned(cloudPath), Is.False);
                nativeApi.SetPinState(cloudPath, WindowsCloudFilesPinState.Pinned);
                Assert.That(new WindowsPinnedFileListing().MayBePinned(cloudPath), Is.True);
                nativeApi.SetPinState(cloudPath, WindowsCloudFilesPinState.Unspecified);
                Assert.That(new WindowsPinnedFileListing().MayBePinned(cloudPath), Is.False);
                File.SetAttributes(cloudPath, File.GetAttributes(cloudPath) | (FileAttributes)0x00080000);
                Assert.That(new WindowsPinnedFileListing().MayBePinned(cloudPath), Is.True);
            }
            finally
            {
                nativeApi.UnregisterSyncRoot(root);
                registrar.Unregister(pairId, root);
                Directory.Delete(root, recursive: true);
            }
        }

        private static void AssertMatchesDisk(LocalTreeLookupSnapshot tree, string root, long expectedCloudSize)
        {
            LocalFileSnapshot cloud = tree.FilesByPath[SyncPath.ToKey("cloud.bin")];
            LocalFileSnapshot local = tree.FilesByPath[SyncPath.ToKey("local.txt")];
            Assert.Multiple(() =>
            {
                Assert.That(tree.FilesByPath, Has.Count.EqualTo(2));
                Assert.That(cloud.IsCloudFilesPlaceholder, Is.True);
                Assert.That(cloud.IsCloudFilesOnlineOnlyPlaceholder, Is.True);
                Assert.That(cloud.SizeBytes, Is.EqualTo(expectedCloudSize));
                Assert.That(cloud.LastWriteUtc, Is.EqualTo(File.GetLastWriteTimeUtc(Path.Combine(root, "cloud.bin"))));
                Assert.That(local.IsCloudFilesPlaceholder, Is.False);
                Assert.That(local.SizeBytes, Is.EqualTo(5));
                Assert.That(local.LastWriteUtc, Is.EqualTo(File.GetLastWriteTimeUtc(Path.Combine(root, "local.txt"))));
            });
        }
    }
}
