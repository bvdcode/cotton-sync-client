// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public async Task RunOnceAsync_NewFolderTakesTheNameOfMovedFolder_KeepsBoth(bool full, bool renameReported)
        {
            const string oldPath = "New folder";
            const string newPath = "Books";
            const string content = "lesson";
            WriteFile(newPath + "/lesson.txt", content);
            WriteFile(oldPath + "/lesson.txt", "draft");
            RemoteDirectorySnapshot folder = RemoteDirectory(oldPath);
            NodeFileManifestDto file = RemoteFile(oldPath + "/lesson.txt", HashText(content), sizeBytes: content.Length);
            file.NodeId = folder.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, oldPath, folder.Node);
            await InsertBaselineAsync(store, oldPath + "/lesson.txt", file.ContentHash, file, content.Length);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { [newPath] = folder.Node.Id }));
            string[] changed = [oldPath, oldPath + "/lesson.txt", newPath];
            LocalPathRename[] renames = renameReported ? [new LocalPathRename(oldPath, newPath)] : [];

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = full
                    ? SyncRunScope.ForFull(changed, [], renames)
                    : SyncRunScope.ForLocalChangedPaths(changed, [], renames),
            });

            SyncStateEntry? movedFolder = await store.GetAsync("pair-a", newPath);
            SyncStateEntry? movedFile = await store.GetAsync("pair-a", newPath + "/lesson.txt");
            Assert.Multiple(() =>
            {
                Assert.That(directories.Renames.Select(rename => rename.NodeId), Is.EqualTo(new[] { folder.Node.Id }));
                Assert.That(directories.Creates, Has.Count.EqualTo(1));
                Assert.That(movedFolder?.RemoteNodeId, Is.EqualTo(folder.Node.Id));
                Assert.That(movedFile?.RemoteFileId, Is.EqualTo(file.Id));
                Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { oldPath + "/lesson.txt" }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        [TestCase(false, true)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(true, false)]
        public async Task RunOnceAsync_CompletedRenameIsRepeated_KeepsBothFoldersApart(bool full, bool secondIsMarked)
        {
            WriteFile("Second/first.txt", "first");
            WriteFile("Third/draft.txt", "draft");
            RemoteDirectorySnapshot moved = RemoteDirectory("First");
            RemoteDirectorySnapshot reused = RemoteDirectory("New folder");
            NodeFileManifestDto movedFile = RemoteFile("First/first.txt", HashText("first"), sizeBytes: 5);
            movedFile.NodeId = moved.Node.Id;
            NodeFileManifestDto reusedFile = RemoteFile("New folder/draft.txt", HashText("draft"), sizeBytes: 5);
            reusedFile.NodeId = reused.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(movedFile, reusedFile);
            tree.Directories.Add(moved);
            tree.Directories.Add(reused);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, "First", moved.Node);
            await InsertDirectoryBaselineAsync(store, "New folder", reused.Node);
            await InsertBaselineAsync(store, "First/first.txt", movedFile.ContentHash, movedFile, 5);
            await InsertBaselineAsync(store, "New folder/draft.txt", reusedFile.ContentHash, reusedFile, 5);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(moved.Node);
            directories.ExistingDirectories.Add(reused.Node);
            FakeRemoteFileSynchronizer files = new();
            Dictionary<string, Guid> identities = new() { ["Second"] = moved.Node.Id };
            if (secondIsMarked)
            {
                identities["Third"] = reused.Node.Id;
            }
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(identities));
            string[] changed = ["First", "New folder", "Second", "Third"];
            LocalPathRename[] renames =
            [
                new("New folder", "First"),
                new("First", "Second"),
                new("New folder", "Third"),
            ];

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = full
                    ? SyncRunScope.ForFull(changed, [], renames)
                    : SyncRunScope.ForLocalChangedPaths(changed, [], renames),
            });

            SyncStateEntry? movedFolder = await store.GetAsync("pair-a", "Second");
            SyncStateEntry? movedState = await store.GetAsync("pair-a", "Second/first.txt");
            SyncStateEntry? reusedFolder = await store.GetAsync("pair-a", "Third");
            SyncStateEntry? reusedState = await store.GetAsync("pair-a", "Third/draft.txt");
            Assert.Multiple(() =>
            {
                Assert.That(movedFolder?.RemoteNodeId, Is.EqualTo(moved.Node.Id));
                Assert.That(movedState?.RemoteFileId, Is.EqualTo(movedFile.Id));
                Assert.That(files.Deletes.Select(delete => delete.NodeFileId), Has.No.Member(movedFile.Id));
                Assert.That(reusedState?.RemoteFileId, Is.Not.Null);
                if (secondIsMarked)
                {
                    Assert.That(reusedFolder?.RemoteNodeId, Is.EqualTo(reused.Node.Id));
                    Assert.That(reusedState?.RemoteFileId, Is.EqualTo(reusedFile.Id));
                    Assert.That(files.Deletes, Is.Empty);
                    Assert.That(files.Uploads, Is.Empty);
                }
            });
        }
    }
}
