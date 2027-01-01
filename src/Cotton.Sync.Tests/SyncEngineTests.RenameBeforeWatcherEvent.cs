// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Models.Enums;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteChangeArrivesBeforeLocalRenameEvent_KeepsTheCloudFile(
            SyncPairMaterializationMode mode)
        {
            const string sourcePath = "created.txt";
            const string targetPath = "renamed.txt";
            const string content = "document";
            WriteFile(targetPath, content);
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText(content), sizeBytes: content.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(new LocalFileScanner(), RemoteTree(remote), remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, sourcePath, remote.ContentHash, remote, content.Length);

            SyncRunResult first = await engine.RunOnceAsync(Pair(mode), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([sourcePath]),
                RemoteChanges = RemoteChangeFeedSnapshot.FromChanges(
                    [RemoteDeleteChange(1, SyncChangeKind.FileCreated, remote.Id, sourcePath)]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(first.RequiresUserAction, Is.False);
                Assert.That(first.HasDeferredLocalPaths, Is.False);
            });

            await engine.RunOnceAsync(Pair(mode), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([sourcePath, targetPath], [],
                    [new LocalPathRename(sourcePath, targetPath)]),
            });

            SyncStateEntry? moved = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(moved?.RemoteFileId, Is.EqualTo(remote.Id));
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror, false)]
        [TestCase(SyncPairMaterializationMode.FullMirror, true)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, false)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, true)]
        public async Task RunOnceAsync_RemoteChangeWithObservedLocalRemoval_DeletesTheCloudFile(
            SyncPairMaterializationMode mode, bool renamedToMissingFile)
        {
            const string path = "created.txt";
            NodeFileManifestDto remote = RemoteFile(path, HashText("document"));
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(new LocalFileScanner(), RemoteTree(remote), remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, path, remote.ContentHash, remote);

            await engine.RunOnceAsync(Pair(mode), new SyncRunOptions
            {
                Scope = renamedToMissingFile
                    ? SyncRunScope.ForLocalChangedPaths([path], [], [new LocalPathRename(path, "missing.txt")])
                    : SyncRunScope.ForLocalChangedPaths([path], [path]),
                RemoteChanges = RemoteChangeFeedSnapshot.FromChanges(
                    [RemoteDeleteChange(1, SyncChangeKind.FileCreated, remote.Id, path)]),
            });

            Assert.That(remoteFiles.Deletes, Has.Count.EqualTo(1));
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteChangeArrivesBeforeLocalFolderRenameEvent_KeepsTheCloudFolder(
            SyncPairMaterializationMode mode)
        {
            const string folderPath = "New folder";
            RemoteDirectorySnapshot folder = RemoteDirectory(folderPath);
            RemoteTreeSnapshot tree = RemoteTree();
            tree.Directories.Add(folder);
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(stateStore, folderPath, folder.Node);
            SyncEngine engine = new(new LocalFileScanner(), new FakeRemoteTreeCrawler(tree),
                new FakeRemoteFileSynchronizer(), stateStore, remoteDirectories: remoteDirectories);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([folderPath]),
                RemoteChanges = RemoteChangeFeedSnapshot.FromChanges(
                    [RemoteDeleteChange(1, SyncChangeKind.FolderCreated, folder.Node.Id, folderPath)]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
            });
        }
    }
}
