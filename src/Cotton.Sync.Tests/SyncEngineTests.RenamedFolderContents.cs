// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Text;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror, false)]
        [TestCase(SyncPairMaterializationMode.FullMirror, true)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, false)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, true)]
        public async Task RunOnceAsync_FolderLeftItsPlace_DoesNotRecreateItForCloudItems(
            SyncPairMaterializationMode mode, bool nestedFolder)
        {
            const string folderPath = "Books";
            string filePath = nestedFolder ? "Books/Drafts/lesson.pdf" : "Books/lesson.pdf";
            (SyncRunResult result, FakeRemoteFileSynchronizer files, FakeRemoteFilePlaceholderWriter writer) =
                await RunFolderLeftItsPlaceAsync(mode, folderPath, filePath, []);

            Assert.Multiple(() =>
            {
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(writer.Requests, Is.Empty);
                Assert.That(Directory.Exists(Path.Combine(_root, folderPath)), Is.False);
                Assert.That(result.DeferredLocalPaths, Does.Contain(filePath));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_FolderWasDeleted_KeepsNewCloudFile()
        {
            const string folderPath = "Books";
            const string filePath = "Books/lesson.pdf";
            (SyncRunResult result, FakeRemoteFileSynchronizer files, _) = await RunFolderLeftItsPlaceAsync(
                SyncPairMaterializationMode.FullMirror, folderPath, filePath, [folderPath]);

            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.DownloadCalls, Has.Count.EqualTo(1));
                Assert.That(File.Exists(Path.Combine(_root, "Books", "lesson.pdf")), Is.True);
                Assert.That(result.HasDeferredLocalPaths, Is.False);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_CloudMovesItemIntoFolderThatLeftItsPlace_KeepsLocalItem(bool moveFolder)
        {
            const string targetFolder = "Books";
            const string content = "lesson";
            string sourceFolder = moveFolder ? "Drafts" : "Inbox";
            string sourcePath = sourceFolder + "/lesson.txt";
            string targetPath = moveFolder ? "Books/Drafts/lesson.txt" : "Books/lesson.txt";
            WriteFile(sourcePath, content);
            RemoteDirectorySnapshot books = RemoteDirectory(targetFolder);
            NodeFileManifestDto remote = RemoteFile(targetPath, HashText(content), sizeBytes: content.Length);
            RemoteTreeSnapshot tree = RemoteTree(remote);
            tree.Directories.Add(books);
            RemoteDirectorySnapshot source = moveFolder
                ? RemoteDirectory("Books/Drafts", books.Node.Id)
                : RemoteDirectory(sourceFolder);
            tree.Directories.Add(source);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, targetFolder, books.Node);
            await InsertDirectoryBaselineAsync(store, sourceFolder, source.Node);
            await InsertBaselineAsync(store, sourcePath, remote.ContentHash, remote, content.Length);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: new FakeRemoteDirectorySynchronizer());

            SyncRunResult result = await engine.RunOnceAsync(Pair(), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([sourceFolder, sourcePath, targetPath]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, sourceFolder, "lesson.txt")), Is.EqualTo(content));
                Assert.That(Directory.Exists(Path.Combine(_root, targetFolder)), Is.False);
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(result.DeferredLocalPaths, Does.Contain(sourcePath).And.Contain(targetPath));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task RunOnceAsync_OnlineOnlyFileLeavesDuringTheRun_IsNotRecreated(bool tracked)
        {
            const string path = "lesson.pdf";
            NodeFileManifestDto original = RemoteFile(path, HashText("lesson"));
            NodeFileManifestDto changed = RemoteFile(path, HashText("new lesson"));
            changed.Id = original.Id;
            SqliteSyncStateStore store = new(_databasePath);
            if (tracked)
            {
                await InsertPlaceholderBaselineAsync(store, path, original);
            }
            FakeRemoteFilePlaceholderWriter writer = new()
            {
                Failure = new LocalPlaceholderMissingException(path, new FileNotFoundException()),
            };
            SyncEngine engine = new(
                new FakeLocalFileScanner(CloudFilesPlaceholderLocal(path, original.SizeBytes)),
                new DescendantPathRemoteTreeCrawler(RemoteTree(changed)),
                new FakeRemoteFileSynchronizer(),
                store,
                remoteFilePlaceholderWriter: writer);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? entry = await store.GetAsync("pair-a", path);
            Assert.Multiple(() =>
            {
                Assert.That(writer.Requests.Select(static request => request.MustExist), Is.EqualTo(new[] { true }));
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { path }));
                Assert.That(entry?.RemoteContentHash, Is.EqualTo(tracked ? original.ContentHash : null));
            });
        }

        private async Task<(SyncRunResult Result, FakeRemoteFileSynchronizer Files, FakeRemoteFilePlaceholderWriter Writer)>
            RunFolderLeftItsPlaceAsync(
                SyncPairMaterializationMode mode, string folderPath, string filePath, string[] deletedPaths)
        {
            RemoteDirectorySnapshot folder = RemoteDirectory(folderPath);
            NodeFileManifestDto remote = RemoteFile(filePath, HashText("lesson"), sizeBytes: 6);
            RemoteTreeSnapshot tree = RemoteTree(remote);
            tree.Directories.Add(folder);
            string parentPath = filePath[..filePath.LastIndexOf('/')];
            if (parentPath != folderPath)
            {
                tree.Directories.Add(RemoteDirectory(parentPath, folder.Node.Id));
            }
            FakeRemoteFileSynchronizer files = new() { Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("lesson") } };
            FakeRemoteFilePlaceholderWriter writer = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, folderPath, folder.Node);
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: new FakeRemoteDirectorySynchronizer(), remoteFilePlaceholderWriter: writer);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([.. deletedPaths, filePath], deletedPaths),
            });
            return (result, files, writer);
        }
    }
}
