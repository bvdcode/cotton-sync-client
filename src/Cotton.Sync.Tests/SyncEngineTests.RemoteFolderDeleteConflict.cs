// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Models.Enums;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_ConfirmedRemoteFolderDeleteUploadsEditedChildAndRemovesOtherChildren()
        {
            const string folderPath = "Archive";
            const string editedPath = "Archive/edited.txt";
            const string removedPath = "Archive/removed.txt";
            RemoteDirectorySnapshot folder = RemoteDirectory(folderPath);
            NodeFileManifestDto editedRemote = RemoteFile(editedPath, HashText("baseline edit"), sizeBytes: 13);
            NodeFileManifestDto removedRemote = RemoteFile(removedPath, HashText("baseline"), sizeBytes: 8);
            WriteFile(editedPath, "local edit");
            WriteFile(removedPath, "baseline");
            LocalFileSnapshot editedLocal = LocalFile(editedPath, "local edit");
            LocalFileSnapshot removedLocal = LocalFile(removedPath, "baseline");
            FakeLocalFileScanner scanner = new(editedLocal, removedLocal)
            {
                Directories = { LocalDirectory(folderPath) },
            };
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(stateStore, folderPath, folder.Node);
            await InsertBaselineAsync(stateStore, editedPath, editedRemote.ContentHash, editedRemote);
            await InsertBaselineAsync(stateStore, removedPath, removedRemote.ContentHash, removedRemote);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            SyncEngine engine = new(
                scanner,
                new FakeRemoteTreeCrawler(EmptyRemoteTree()),
                remoteFiles,
                stateStore,
                localWriter: new MixedLocalWriter(),
                remoteDirectories: remoteDirectories);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    RemoteChanges = RemoteChangeFeedSnapshot.FromChanges(
                        [RemoteDeleteChange(1, SyncChangeKind.FolderDeleted, folder.Node.Id, folderPath)]),
                });

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { editedPath }));
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(File.Exists(Path.Combine(_root, editedPath)), Is.True);
                Assert.That(File.Exists(Path.Combine(_root, removedPath)), Is.False);
            });
        }
    }
}
