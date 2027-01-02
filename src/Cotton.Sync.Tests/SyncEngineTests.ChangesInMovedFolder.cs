// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_FilesChangeBeforeTheirFolderIsRenamed_AppliesTheChanges(bool renamedTwice)
        {
            const string oldPath = "New folder";
            const string passedPath = "Drafts";
            const string newPath = "Books";
            WriteFile(newPath + "/edited.txt", "second");
            WriteFile(newPath + "/kept.txt", "kept");
            WriteFile(newPath + "/new.txt", "new");
            RemoteDirectorySnapshot folder = RemoteDirectory(oldPath);
            NodeFileManifestDto edited = RemoteFile(oldPath + "/edited.txt", HashText("first"), sizeBytes: 5);
            NodeFileManifestDto deleted = RemoteFile(oldPath + "/deleted.txt", HashText("deleted"), sizeBytes: 7);
            NodeFileManifestDto kept = RemoteFile(oldPath + "/kept.txt", HashText("kept"), sizeBytes: 4);
            RemoteTreeSnapshot tree = RemoteTree(edited, deleted, kept);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, oldPath, folder.Node);
            foreach (RemoteFileSnapshot file in tree.Files)
            {
                file.File.NodeId = folder.Node.Id;
                await InsertBaselineAsync(store, file.RelativePath, file.File.ContentHash, file.File, file.File.SizeBytes);
            }
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new MarkedFolderScanner(newPath), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { [newPath] = folder.Node.Id }));
            string changedIn = renamedTwice ? passedPath : oldPath;
            List<LocalPathRename> renames = renamedTwice
                ? [new(oldPath, passedPath), new(passedPath, newPath)]
                : [new(oldPath, newPath)];

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [oldPath, changedIn, newPath, changedIn + "/edited.txt", changedIn + "/new.txt"],
                    [changedIn + "/deleted.txt"],
                    renames),
            });

            SyncStateEntry? keptEntry = await store.GetAsync("pair-a", newPath + "/kept.txt");
            Assert.Multiple(() =>
            {
                Assert.That(files.Uploads.Select(upload => upload.RelativePath),
                    Is.EquivalentTo(new[] { newPath + "/edited.txt", newPath + "/new.txt" }));
                Assert.That(files.Deletes.Select(delete => delete.NodeFileId), Is.EqualTo(new[] { deleted.Id }));
                Assert.That(keptEntry?.RemoteFileId, Is.EqualTo(kept.Id));
                Assert.That(result.HasDeferredLocalPaths, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_FolderIsRenamedWhileItsFileIsCopied_KeepsBothFiles()
        {
            const string oldPath = "Drafts";
            const string newPath = "Books";
            WriteFile(newPath + "/lesson.txt", "lesson");
            WriteFile("copy.txt", "lesson");
            RemoteDirectorySnapshot folder = RemoteDirectory(oldPath);
            NodeFileManifestDto file = RemoteFile(oldPath + "/lesson.txt", HashText("lesson"), sizeBytes: 6);
            file.NodeId = folder.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, oldPath, folder.Node);
            await InsertBaselineAsync(store, oldPath + "/lesson.txt", file.ContentHash, file, 6);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new MarkedFolderScanner(newPath), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { [newPath] = folder.Node.Id }));

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([oldPath, newPath, "copy.txt"], [], [new(oldPath, newPath)]),
            });

            SyncStateEntry? entry = await store.GetAsync("pair-a", newPath + "/lesson.txt");
            Assert.Multiple(() =>
            {
                Assert.That(files.Moves, Is.Empty);
                Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { "copy.txt" }));
                Assert.That(entry?.RemoteFileId, Is.EqualTo(file.Id));
            });
        }
    }
}
