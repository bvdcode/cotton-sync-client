// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_ObservedDirectoryRenameDownloadsRemoteChangeUnderMovedFolder()
        {
            const string parentPath = "Library";
            const string sourceRootPath = parentPath + "/Original";
            const string sourceFilePath = sourceRootPath + "/book.txt";
            const string targetRootPath = parentPath + "/Renamed";
            const string targetFilePath = targetRootPath + "/book.txt";
            const string oldContent = "old content";
            const string newContent = "new remote content";
            Guid rootId = Guid.NewGuid();
            Guid fileId = Guid.NewGuid();

            RemoteDirectorySnapshot parent = RemoteDirectory(parentPath);
            RemoteDirectorySnapshot sourceRoot = RemoteDirectory(sourceRootPath, parent.Node.Id);
            sourceRoot.Node.Id = rootId;
            NodeFileManifestDto baselineFile = RemoteFile(
                sourceFilePath,
                HashText(oldContent),
                fileId,
                oldContent.Length);
            baselineFile.NodeId = rootId;
            RemoteDirectorySnapshot movedRoot = RemoteDirectory(targetRootPath, parent.Node.Id);
            movedRoot.Node.Id = rootId;
            NodeFileManifestDto changedFile = RemoteFile(
                targetFilePath,
                HashText(newContent),
                fileId,
                newContent.Length);
            changedFile.NodeId = rootId;
            RemoteTreeSnapshot remoteTree = RemoteTree(changedFile);
            remoteTree.Directories.AddRange([parent, movedRoot]);

            WriteFile(targetFilePath, oldContent);
            FakeLocalFileScanner scanner = new(LocalFile(targetFilePath, oldContent))
            {
                Directories =
                {
                    LocalDirectory(parentPath),
                    LocalDirectory(targetRootPath),
                },
            };
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[fileId] = Encoding.UTF8.GetBytes(newContent);
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            remoteDirectories.ExistingDirectories.AddRange([parent.Node, movedRoot.Node]);
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                scanner,
                new DescendantPathRemoteTreeCrawler(remoteTree),
                remoteFiles,
                stateStore,
                remoteDirectories: remoteDirectories);
            await InsertDirectoryBaselineAsync(stateStore, parentPath, parent.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourceRootPath, sourceRoot.Node);
            await InsertBaselineAsync(
                stateStore,
                sourceFilePath,
                baselineFile.ContentHash,
                baselineFile,
                oldContent.Length);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [sourceRootPath, sourceFilePath, targetRootPath, targetFilePath],
                        [],
                        [new LocalPathRename(sourceRootPath, targetRootPath)]),
                });

            SyncStateEntry? sourceEntry = await stateStore.GetAsync("pair-a", sourceRootPath);
            SyncStateEntry? targetEntry = await stateStore.GetAsync("pair-a", targetRootPath);
            SyncStateEntry? fileEntry = await stateStore.GetAsync("pair-a", targetFilePath);
            string[] conflictFiles = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { fileId }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(_root, targetFilePath)), Is.EqualTo(oldContent));
                Assert.That(conflictFiles, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflictFiles[0]), Is.EqualTo(newContent));
                Assert.That(sourceEntry, Is.Null);
                Assert.That(targetEntry?.RemoteNodeId, Is.EqualTo(rootId));
                Assert.That(fileEntry?.RemoteFileId, Is.EqualTo(fileId));
                Assert.That(fileEntry?.RemoteContentHash, Is.EqualTo(changedFile.ContentHash));
                Assert.That(result.Activities.Select(activity => activity.Kind),
                    Is.EqualTo(new[] { SyncActivityKind.Conflict }));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }
    }
}
