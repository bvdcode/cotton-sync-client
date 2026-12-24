// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Nodes;
using Cotton.Files;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Security.Cryptography;
using System.Text;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesNativeApiIntegrationTests
    {
        [TestCase(false, null)]
        [TestCase(true, null)]
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false, true)]
        [TestCase(true, true, true)]
        [Explicit("Registers a temporary Windows Cloud Files sync root.")]
        public async Task SyncNewDirectory_ThenRenamePreservesCloudFilesIdentity(
            bool fullReconcile, bool? hydratedFile, bool moveParentAndChild = false)
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-cloud-files-new-folder-" + Guid.NewGuid().ToString("N"));
            string statePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db");
            SyncPairSettings pair = new()
            {
                Id = Guid.NewGuid(), LocalRootPath = root, RemoteRootNodeId = Guid.NewGuid(),
                Mode = SyncPairMode.WindowsVirtualFiles, IsEnabled = true,
            };
            WindowsCloudFilesNativeApi nativeApi = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(GetShellHelperPath());
            WindowsCloudFilesAdapter adapter = new(nativeApi: nativeApi, storageProviderRegistrar: registrar);
            SqliteSyncStateStore stateStore = new(statePath);
            await stateStore.InitializeAsync();
            DirectoryRenameRemoteFixture remote = new(new NodeDto { Id = pair.RemoteRootNodeId, Name = "Root" });
            SyncEngine engine = new(new LocalFileScanner(), remote, remote, stateStore, remoteDirectories: remote);
            SyncPair syncPair = new()
            {
                SyncPairId = pair.Id.ToString("D"), LocalRootPath = root, RemoteRootNodeId = pair.RemoteRootNodeId,
                MaterializationMode = SyncPairMaterializationMode.WindowsVirtualFiles,
            };
            Directory.CreateDirectory(root);
            byte[] content = Encoding.UTF8.GetBytes("video contents remain unchanged after each folder rename");
            string contentHash = Convert.ToHexStringLower(SHA256.HashData(content));
            WindowsCloudFilesHydrationCoordinator handler = new(
                new VersionedHydrationContentProvider(new Dictionary<string, byte[]> { [contentHash] = content }), nativeApi);
            try
            {
                using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(pair, handler);
                Directory.CreateDirectory(Path.Combine(root, "Backups", "New folder"));
                await engine.RunOnceAsync(syncPair);
                foreach (string path in new[] { "Backups/New folder", "Backups" })
                {
                    SyncStateEntry state = (await stateStore.GetAsync(pair.Id.ToString("D"), path))!;
                    adapter.CreateDirectoryPlaceholder(WindowsCloudFilesDirectoryRequestFactory.Create(pair, state, path));
                }

                string oldPath = "Backups/New folder";
                WindowsCloudFilesDirectoryPlaceholderIdentity original = WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(
                    nativeApi.GetPlaceholderIdentity(Path.Combine(root, "Backups", "New folder")));
                NodeFileManifestDto file = new()
                {
                    Id = Guid.NewGuid(), NodeId = original.NodeId, FileManifestId = Guid.NewGuid(),
                    Name = "video.mp4", SizeBytes = content.Length, ContentHash = contentHash, ETag = "original",
                    CreatedAt = DateTime.UtcNow.AddMinutes(-1), UpdatedAt = DateTime.UtcNow.AddMinutes(-1),
                };
                if (hydratedFile.HasValue)
                {
                    string filePath = oldPath + "/" + file.Name;
                    remote.AddFile(filePath, file);
                    RemoteFilePlaceholderResult placeholder = adapter.CreateFilePlaceholder(new(
                        syncPair.SyncPairId, root, pair.RemoteRootNodeId, filePath, file));
                    string localPath = Path.Combine(root, filePath);
                    if (hydratedFile.Value)
                    {
                        Assert.That((await ReadExternallyAsync(localPath)).Trim().ToLowerInvariant(), Is.EqualTo(contentHash));
                        nativeApi.SetPinState(localPath, WindowsCloudFilesPinState.Pinned);
                    }
                    await stateStore.UpsertAsync(new SyncStateEntry
                    {
                        SyncPairId = syncPair.SyncPairId, RelativePath = filePath, Kind = SyncEntryKind.File,
                        RemoteNodeId = file.NodeId, RemoteFileId = file.Id, RemoteFileManifestId = file.FileManifestId,
                        RemoteContentHash = contentHash, RemoteETag = file.ETag, RemoteSizeBytes = file.SizeBytes,
                        LocalContentHash = hydratedFile.Value ? contentHash : null,
                        LocalLastWriteUtc = hydratedFile.Value ? File.GetLastWriteTimeUtc(localPath) : null,
                        LocalSizeBytes = hydratedFile.Value ? content.Length : null,
                        PlaceholderIdentity = placeholder.PlaceholderIdentity,
                        PlaceholderHydrationState = hydratedFile.Value
                            ? SyncPlaceholderHydrationState.Hydrated : SyncPlaceholderHydrationState.RemoteOnly,
                    });
                }

                if (moveParentAndChild)
                {
                    string destination = "New folder";
                    Directory.Move(Path.Combine(root, "Backups"), Path.Combine(root, "Archive"));
                    Directory.Move(Path.Combine(root, "Archive", destination), Path.Combine(root, destination));
                    LocalPathRename[] moves = [new("Backups", "Archive"), new("Archive/New folder", destination)];
                    SyncRunOptions nested = new()
                    {
                        Scope = fullReconcile ? SyncRunScope.ForFull(moves) :
                            SyncRunScope.ForLocalChangedPaths(["Backups", "Archive", "Archive/New folder", destination], [], moves),
                    };
                    SyncRunResult moved = await engine.RunOnceAsync(syncPair, nested);
                    Assert.That(moved.RequiresUserAction, Is.False);
                    foreach (string path in new[] { "Archive", destination })
                    {
                        SyncStateEntry state = (await stateStore.GetAsync(syncPair.SyncPairId, path))!;
                        nativeApi.SetInSyncState(Path.Combine(root, path));
                        adapter.CreateDirectoryPlaceholder(WindowsCloudFilesDirectoryRequestFactory.Create(pair, state, path));
                    }
                    string targetFile = destination + "/" + file.Name;
                    adapter.CreateFilePlaceholder(new(syncPair.SyncPairId, root, pair.RemoteRootNodeId, targetFile, file,
                        hydratedFile == true ? SyncPlaceholderHydrationState.Hydrated : SyncPlaceholderHydrationState.RemoteOnly));
                    DesktopCloudFilesPlaceholderWriter reader = new(cloudFilesAdapter: adapter);
                    SyncEngine restarted = new(new LocalFileScanner(), remote, remote,
                        new SqliteSyncStateStore(statePath), remoteDirectories: remote);
                    SyncRunResult repeated = await restarted.RunOnceAsync(syncPair);
                    Assert.Multiple(() =>
                    {
                        Assert.That(reader.ReadDirectoryId(syncPair, destination), Is.EqualTo(original.NodeId));
                        Assert.That(reader.ReadFileId(syncPair, targetFile), Is.EqualTo(file.Id));
                        Assert.That(repeated.RequiresUserAction, Is.False);
                        Assert.That(remote.Creates, Is.EqualTo(2));
                        Assert.That(remote.Renames, Is.EqualTo(2));
                        Assert.That(remote.Deletes, Is.Zero);
                        Assert.That(Directory.GetFileSystemEntries(Path.Combine(root, "Archive")), Is.Empty);
                    });
                    Assert.That((await ReadExternallyAsync(Path.Combine(root, targetFile))).Trim().ToLowerInvariant(),
                        Is.EqualTo(contentHash));
                    return;
                }

                foreach (string name in new[] { "Reports", "Final reports", "Archived reports" })
                {
                    string newPath = "Backups/" + name;
                    string target = Path.Combine(root, newPath);
                    Directory.Move(Path.Combine(root, oldPath), target);
                    LocalPathRename[] renames = [new(oldPath, newPath)];
                    SyncRunOptions options = new()
                    {
                        Scope = fullReconcile ? SyncRunScope.ForFull(renames)
                            : SyncRunScope.ForLocalChangedPaths([oldPath, newPath, "Unrelated/subtitle.srt"], [], renames),
                    };

                    SyncRunResult result = await engine.RunOnceAsync(syncPair, options);
                    SyncStateEntry renamedState = (await stateStore.GetAsync(syncPair.SyncPairId, newPath))!;
                    nativeApi.SetInSyncState(target);
                    adapter.CreateDirectoryPlaceholder(WindowsCloudFilesDirectoryRequestFactory.Create(pair, renamedState, newPath));
                    WindowsCloudFilesDirectoryPlaceholderIdentity updated = WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(
                        nativeApi.GetPlaceholderIdentity(target));
                    Assert.Multiple(() =>
                    {
                        Assert.That(renamedState.RemoteNodeId, Is.EqualTo(original.NodeId));
                        Assert.That(updated.NodeId, Is.EqualTo(original.NodeId));
                        Assert.That(updated.RelativePath, Is.EqualTo(newPath));
                        Assert.That(Directory.Exists(Path.Combine(root, oldPath)), Is.False);
                        Assert.That(remote.Creates, Is.EqualTo(2));
                        Assert.That(remote.Deletes, Is.Zero);
                        Assert.That(result.RequiresUserAction, Is.False);
                    });
                    if (hydratedFile.HasValue)
                    {
                        string filePath = newPath + "/" + file.Name;
                        adapter.CreateFilePlaceholder(new(syncPair.SyncPairId, root, pair.RemoteRootNodeId,
                            filePath, file, hydratedFile.Value
                                ? SyncPlaceholderHydrationState.Hydrated : SyncPlaceholderHydrationState.RemoteOnly));
                        Assert.That(WindowsCloudFilesPlaceholderIdentity.Parse(nativeApi.GetPlaceholderIdentity(
                            Path.Combine(root, filePath))).NodeFileId, Is.EqualTo(file.Id));
                        if (hydratedFile.Value)
                        {
                            Assert.That((await ReadExternallyAsync(Path.Combine(root, filePath))).Trim().ToLowerInvariant(),
                                Is.EqualTo(contentHash));
                        }
                    }
                    await engine.RunOnceAsync(syncPair);
                    oldPath = newPath;
                }
                Assert.That(remote.Renames, Is.EqualTo(3));
                Assert.That(Directory.GetDirectories(Path.Combine(root, "Backups")), Has.Length.EqualTo(1));
            }
            finally
            {
                nativeApi.UnregisterSyncRoot(root);
                registrar.Unregister(pair.Id, root);
                Directory.Delete(root, recursive: true);
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                File.Delete(statePath);
                File.Delete(statePath + "-wal");
                File.Delete(statePath + "-shm");
            }
        }
    }
}
