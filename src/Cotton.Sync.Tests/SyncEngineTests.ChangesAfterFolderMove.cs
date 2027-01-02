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
        private const string LeftFolder = "Drafts";
        private const string CurrentFolder = "Books";
        private const string ParentFolder = "Archive";
        private const string TrackedFile = "plan.txt";
        private const string MovedFolder = ParentFolder + "/" + LeftFolder;

        [TestCase(CurrentFolder)]
        [TestCase(MovedFolder)]
        public async Task RunOnceAsync_EarlierPassMovedTheFolder_UploadsItsNewFile(string currentFolder)
        {
            FakeRemoteFileSynchronizer files = await RunAfterFolderMoveAsync(
                currentFolder,
                () => WriteFile(currentFolder + "/new.txt", "new"),
                SyncRunScope.ForLocalChangedPaths([LeftFolder + "/new.txt"]));

            Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { currentFolder + "/new.txt" }));
        }

        [TestCase(CurrentFolder)]
        [TestCase(MovedFolder)]
        public async Task RunOnceAsync_EarlierPassMovedTheFolder_MovesItsRenamedFile(string currentFolder)
        {
            FakeRemoteFileSynchronizer files = await RunAfterFolderMoveAsync(
                currentFolder,
                () => File.Move(
                    Path.Combine(_root, currentFolder, TrackedFile), Path.Combine(_root, currentFolder, "final.txt")),
                SyncRunScope.ForLocalChangedPaths(
                    [LeftFolder + "/" + TrackedFile, LeftFolder + "/final.txt"], [],
                    [new(LeftFolder + "/" + TrackedFile, LeftFolder + "/final.txt")]));

            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { currentFolder + "/final.txt" }));
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_EarlierPassMovedTheFolder_DeletesItsDeletedFile()
        {
            FakeRemoteFileSynchronizer files = await RunAfterFolderMoveAsync(
                CurrentFolder,
                () => File.Delete(Path.Combine(_root, CurrentFolder, TrackedFile)),
                SyncRunScope.ForLocalChangedPaths([], [LeftFolder + "/" + TrackedFile]));

            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes, Has.Count.EqualTo(1));
                Assert.That(files.Uploads, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_FolderMovesWhileItsNewFileWaits_UploadsTheFile()
        {
            WriteFile(CurrentFolder + "/new.txt", "new");
            RemoteDirectorySnapshot folder = RemoteDirectory(LeftFolder);
            RemoteTreeSnapshot tree = RemoteTree();
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, LeftFolder, folder.Node);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = CreateMovedFolderEngine(CurrentFolder, folder, tree, store, directories, files);
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);

            LocalFolderMovedException? moved = Assert.ThrowsAsync<LocalFolderMovedException>(
                () => engine.RunOnceAsync(pair, new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([LeftFolder + "/new.txt"]),
                }));
            await engine.RunOnceAsync(pair, new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([LeftFolder + "/new.txt", moved!.RelativePath]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { CurrentFolder + "/new.txt" }));
                Assert.That(directories.Renames, Is.EqualTo(new[] { (folder.Node.Id, CurrentFolder) }));
                Assert.That(directories.Deletes, Is.Empty);
            });
        }

        private static SyncEngine CreateMovedFolderEngine(string currentFolder, RemoteDirectorySnapshot folder, RemoteTreeSnapshot tree,
            SqliteSyncStateStore store, FakeRemoteDirectorySynchronizer directories, FakeRemoteFileSynchronizer files)
        {
            return new SyncEngine(new MarkedFolderScanner(currentFolder), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { [currentFolder] = folder.Node.Id }));
        }

        private async Task<FakeRemoteFileSynchronizer> RunAfterFolderMoveAsync(
            string currentFolder, Action change, SyncRunScope scope)
        {
            WriteFile(currentFolder + "/" + TrackedFile, "plan");
            RemoteDirectorySnapshot parent = RemoteDirectory(ParentFolder);
            RemoteDirectorySnapshot folder = RemoteDirectory(LeftFolder);
            NodeFileManifestDto file = RemoteFile(LeftFolder + "/" + TrackedFile, HashText("plan"), sizeBytes: 4);
            file.NodeId = folder.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.AddRange([parent, folder]);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, ParentFolder, parent.Node);
            await InsertDirectoryBaselineAsync(store, LeftFolder, folder.Node);
            await InsertBaselineAsync(store, tree.Files.Single().RelativePath, file.ContentHash, file, file.SizeBytes);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.AddRange([parent.Node, folder.Node]);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = CreateMovedFolderEngine(currentFolder, folder, tree, store, directories, files);
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
            await engine.RunOnceAsync(pair, new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([currentFolder], [LeftFolder]),
            });

            tree.Directories.Clear();
            tree.Directories.AddRange([parent, new RemoteDirectorySnapshot { RelativePath = currentFolder, Node = folder.Node }]);
            tree.Files.Clear();
            tree.Files.Add(new RemoteFileSnapshot { RelativePath = currentFolder + "/" + TrackedFile, File = file });
            change();
            await engine.RunOnceAsync(pair, new SyncRunOptions { Scope = scope });
            return files;
        }
    }
}
