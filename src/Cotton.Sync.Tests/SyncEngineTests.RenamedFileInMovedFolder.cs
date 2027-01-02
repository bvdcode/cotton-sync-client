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
        public async Task RunOnceAsync_FileRenamedBeforeItsFolderMoves_MovesBoth(bool separatePasses, bool renameReported)
        {
            const string oldPath = "New folder";
            const string newPath = "Books";
            const string oldName = "/draft.txt";
            const string newName = "/lesson.txt";
            const string content = "lesson";
            WriteFile(newPath + newName, content);
            RemoteDirectorySnapshot folder = RemoteDirectory(oldPath);
            NodeFileManifestDto file = RemoteFile(oldPath + oldName, HashText(content), sizeBytes: content.Length);
            file.NodeId = folder.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, oldPath, folder.Node);
            await InsertBaselineAsync(store, oldPath + oldName, file.ContentHash, file, content.Length);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { [newPath] = folder.Node.Id }));
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
            LocalPathRename fileRename = new(oldPath + oldName, oldPath + newName);
            string[] fileChanges = [oldPath + oldName, oldPath + newName];
            string[] deleted = renameReported ? [] : [oldPath];
            List<LocalPathRename> folderRenames = renameReported ? [new LocalPathRename(oldPath, newPath)] : [];
            List<SyncRunResult> results = [];
            if (separatePasses)
            {
                results.Add(await engine.RunOnceAsync(pair, new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(fileChanges, [], [fileRename]),
                }));
                results.Add(await engine.RunOnceAsync(pair, new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([oldPath, newPath], deleted, folderRenames),
                }));
            }
            else
            {
                results.Add(await engine.RunOnceAsync(pair, new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [.. fileChanges, oldPath, newPath], deleted, [fileRename, .. folderRenames]),
                }));
            }

            SyncStateEntry? movedFile = await store.GetAsync("pair-a", newPath + newName);
            Assert.Multiple(() =>
            {
                Assert.That(movedFile?.RemoteFileId, Is.EqualTo(file.Id),
                    string.Join("; ", results.SelectMany(result => result.DeferredLocalPaths)));
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(results.Any(result => result.RequiresUserAction), Is.False);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_FolderRenamedAgainBeforeThePass_KeepsItInTheCloud(bool onlineOnly)
        {
            const string oldPath = "New folder";
            const string passedPath = "Drafts";
            const string newPath = "Books";
            const string name = "/lesson.txt";
            const string content = "lesson";
            WriteFile(newPath + name, content);
            RemoteDirectorySnapshot folder = RemoteDirectory(oldPath);
            NodeFileManifestDto file = RemoteFile(oldPath + name, HashText(content), sizeBytes: content.Length);
            file.NodeId = folder.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, oldPath, folder.Node);
            if (onlineOnly)
            {
                await InsertPlaceholderBaselineAsync(store, oldPath + name, file);
            }
            else
            {
                await InsertBaselineAsync(store, oldPath + name, file.ContentHash, file, content.Length);
            }
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { [newPath] = folder.Node.Id }));

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [oldPath, passedPath], [], [new LocalPathRename(oldPath, passedPath)]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }
    }
}
