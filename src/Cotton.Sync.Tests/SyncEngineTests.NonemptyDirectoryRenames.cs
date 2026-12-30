// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror, false, false)]
        [TestCase(SyncPairMaterializationMode.FullMirror, true, false)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, false, false)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, true, false)]
        [TestCase(SyncPairMaterializationMode.FullMirror, false, true)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, false, true)]
        public async Task RunOnceAsync_ObservedNonemptyDirectoryRename_PreservesSubtreeIdentity(
            SyncPairMaterializationMode mode, bool fullReconcile, bool editedDuringRename)
        {
            const string sourcePath = "Lessons/Original";
            const string targetPath = "Lessons/Final";
            const string childPath = "Module/video.mp4";
            const string content = "video contents";
            string localContent = editedDuringRename ? "updated video contents" : content;
            WriteFile(targetPath + "/" + childPath, localContent);
            RemoteDirectorySnapshot parent = RemoteDirectory("Lessons");
            RemoteDirectorySnapshot original = RemoteDirectory(sourcePath);
            original.Node.ParentId = parent.Node.Id;
            RemoteDirectorySnapshot child = RemoteDirectory(sourcePath + "/Module");
            child.Node.ParentId = original.Node.Id;
            NodeFileManifestDto file = RemoteFile(sourcePath + "/" + childPath, HashText(content), sizeBytes: content.Length);
            file.NodeId = child.Node.Id;
            RemoteTreeSnapshot remoteTree = RemoteTree(file);
            remoteTree.Directories.AddRange([parent, original, child]);
            FakeLocalFileScanner scanner = new(LocalFile(targetPath + "/" + childPath, localContent))
            {
                Directories = { LocalDirectory("Lessons"), LocalDirectory(targetPath), LocalDirectory(targetPath + "/Module") },
            };
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            remoteDirectories.ExistingDirectories.AddRange([parent.Node, original.Node, child.Node]);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(remoteTree), remoteFiles,
                stateStore, remoteDirectories: remoteDirectories);
            await InsertDirectoryBaselineAsync(stateStore, "Lessons", parent.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourcePath, original.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourcePath + "/Module", child.Node);
            await InsertBaselineAsync(stateStore, sourcePath + "/" + childPath, file.ContentHash, file, content.Length);
            LocalPathRename[] renames =
            [
                new(sourcePath, "Lessons/Second"),
                new("Lessons/Second", "Lessons/Third"),
                new("Lessons/Third", targetPath),
            ];
            string[] paths = [sourcePath, "Lessons/Second", "Lessons/Third", targetPath, "Unrelated/subtitle.srt"];
            SyncRunOptions options = new()
            {
                Scope = fullReconcile ? SyncRunScope.ForFull(paths, [], renames)
                    : SyncRunScope.ForLocalChangedPaths(paths, [], renames),
            };

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode), options);

            Assert.Multiple(() =>
            {
                Assert.That(remoteDirectories.Renames, Is.EqualTo(new[] { (original.Node.Id, "Final") }));
                Assert.That(remoteDirectories.Creates, Is.Empty);
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(remoteFiles.Moves, Is.Empty);
                if (editedDuringRename)
                {
                    Assert.That(remoteFiles.Uploads.Single().ExistingRemoteFile?.Id, Is.EqualTo(file.Id));
                }
                else
                {
                    Assert.That(remoteFiles.Uploads, Is.Empty);
                }
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
            });
            Assert.That((await stateStore.GetAsync("pair-a", targetPath))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
            Assert.That((await stateStore.GetAsync("pair-a", targetPath + "/Module"))?.RemoteNodeId, Is.EqualTo(child.Node.Id));
            Assert.That((await stateStore.GetAsync("pair-a", targetPath + "/" + childPath))?.RemoteFileId, Is.EqualTo(file.Id));
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath + "/" + childPath), Is.Null);
            Assert.That(await File.ReadAllTextAsync(Path.Combine(_root, targetPath, childPath)), Is.EqualTo(localContent));
        }

        [Test]
        public async Task RunOnceAsync_ObservedDeepDirectoryRename_PreservesAllDescendantIdentity()
        {
            const string parentPath = "Library";
            const string sourceRootPath = parentPath + "/Original";
            const string sourceShelfPath = sourceRootPath + "/Shelf";
            const string sourceDiscPath = sourceShelfPath + "/Disc1";
            const string sourceFilePath = sourceDiscPath + "/book.pdf";
            const string targetRootPath = parentPath + "/Renamed";
            const string targetShelfPath = targetRootPath + "/Shelf";
            const string targetDiscPath = targetShelfPath + "/Disc1";
            const string targetFilePath = targetDiscPath + "/book.pdf";
            const string content = "book contents";

            RemoteDirectorySnapshot parent = RemoteDirectory(parentPath);
            RemoteDirectorySnapshot sourceRoot = RemoteDirectory(sourceRootPath, parent.Node.Id);
            RemoteDirectorySnapshot sourceShelf = RemoteDirectory(sourceShelfPath, sourceRoot.Node.Id);
            RemoteDirectorySnapshot sourceDisc = RemoteDirectory(sourceDiscPath, sourceShelf.Node.Id);
            NodeFileManifestDto file = RemoteFile(sourceFilePath, HashText(content), sizeBytes: content.Length);
            file.NodeId = sourceDisc.Node.Id;
            RemoteTreeSnapshot remoteTree = RemoteTree(file);
            remoteTree.Directories.AddRange([parent, sourceRoot, sourceShelf, sourceDisc]);

            LocalFileSnapshot localFile = LocalFile(targetFilePath, content);
            localFile.LastWriteUtc = file.UpdatedAt;
            FakeLocalFileScanner scanner = new(localFile)
            {
                Directories =
                {
                    LocalDirectory(parentPath),
                    LocalDirectory(targetRootPath),
                    LocalDirectory(targetShelfPath),
                    LocalDirectory(targetDiscPath),
                },
            };
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            remoteDirectories.ExistingDirectories.AddRange([parent.Node, sourceRoot.Node, sourceShelf.Node, sourceDisc.Node]);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                scanner,
                new DescendantPathRemoteTreeCrawler(remoteTree),
                remoteFiles,
                stateStore,
                remoteDirectories: remoteDirectories);
            await InsertDirectoryBaselineAsync(stateStore, parentPath, parent.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourceRootPath, sourceRoot.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourceShelfPath, sourceShelf.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourceDiscPath, sourceDisc.Node);
            await InsertBaselineAsync(stateStore, sourceFilePath, file.ContentHash, file, file.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [sourceRootPath, sourceShelfPath, sourceDiscPath, sourceFilePath,
                            targetRootPath, targetShelfPath, targetDiscPath, targetFilePath],
                        [],
                        [new LocalPathRename(sourceRootPath, targetRootPath)]),
                });

            IReadOnlyList<SyncStateEntry> state = await stateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(remoteDirectories.Renames, Is.EqualTo(new[] { (sourceRoot.Node.Id, "Renamed") }));
                Assert.That(remoteDirectories.Creates, Is.Empty);
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(state.Single(entry => entry.RelativePath == targetRootPath).RemoteNodeId,
                    Is.EqualTo(sourceRoot.Node.Id));
                Assert.That(state.Single(entry => entry.RelativePath == targetShelfPath).RemoteNodeId,
                    Is.EqualTo(sourceShelf.Node.Id));
                Assert.That(state.Single(entry => entry.RelativePath == targetDiscPath).RemoteNodeId,
                    Is.EqualTo(sourceDisc.Node.Id));
                Assert.That(state.Single(entry => entry.RelativePath == targetFilePath).RemoteFileId,
                    Is.EqualTo(file.Id));
                Assert.That(state.All(entry => !entry.RelativePath.StartsWith(sourceRootPath + "/",
                    StringComparison.Ordinal) && entry.RelativePath != sourceRootPath), Is.True);
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_ResolvesLocalAndRemoteDirectoryMovesTogether(
            SyncPairMaterializationMode materializationMode)
        {
            const string firstDirectoryPath = "A";
            const string secondDirectoryPath = "B";
            const string localFirstDirectoryPath = "_A";
            const string remoteSecondDirectoryPath = "_B";
            const string firstLocalFilePath = localFirstDirectoryPath + "/a1";
            const string firstRemoteFilePath = "A/a1m";
            const string secondLocalFilePath = secondDirectoryPath + "/b1m";
            const string secondRemoteFilePath = remoteSecondDirectoryPath + "/b1";
            const string firstContent = "first";
            const string secondContent = "second";
            Guid firstDirectoryId = Guid.NewGuid();
            Guid secondDirectoryId = Guid.NewGuid();
            Guid firstFileId = Guid.NewGuid();
            Guid secondFileId = Guid.NewGuid();

            RemoteDirectorySnapshot remoteFirstDirectory = RemoteDirectory(firstDirectoryPath);
            remoteFirstDirectory.Node.Id = firstDirectoryId;
            RemoteDirectorySnapshot remoteSecondDirectory = RemoteDirectory(remoteSecondDirectoryPath);
            remoteSecondDirectory.Node.Id = secondDirectoryId;
            NodeFileManifestDto remoteFirstFile = RemoteFile(firstRemoteFilePath, HashText(firstContent), firstFileId,
                firstContent.Length);
            remoteFirstFile.NodeId = firstDirectoryId;
            NodeFileManifestDto remoteSecondFile = RemoteFile(secondRemoteFilePath, HashText(secondContent), secondFileId,
                secondContent.Length);
            remoteSecondFile.NodeId = secondDirectoryId;
            RemoteTreeSnapshot remoteTree = RemoteTree(remoteFirstFile, remoteSecondFile);
            remoteTree.Directories.AddRange([remoteFirstDirectory, remoteSecondDirectory]);

            WriteFile(firstLocalFilePath, firstContent);
            WriteFile(secondLocalFilePath, secondContent);
            FakeLocalFileScanner scanner = new(
                LocalFile(firstLocalFilePath, firstContent),
                LocalFile(secondLocalFilePath, secondContent))
            {
                Directories =
                {
                    LocalDirectory(localFirstDirectoryPath),
                    LocalDirectory(secondDirectoryPath),
                },
            };
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            remoteDirectories.ExistingDirectories.AddRange([remoteFirstDirectory.Node, remoteSecondDirectory.Node]);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[firstFileId] = System.Text.Encoding.UTF8.GetBytes(firstContent);
            remoteFiles.Downloads[secondFileId] = System.Text.Encoding.UTF8.GetBytes(secondContent);
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode == SyncPairMaterializationMode.WindowsVirtualFiles
                ? new FakeRemoteFilePlaceholderWriter()
                : null;
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                scanner,
                new DescendantPathRemoteTreeCrawler(remoteTree),
                remoteFiles,
                stateStore,
                remoteDirectories: remoteDirectories,
                remoteFilePlaceholderWriter: placeholders);
            RemoteDirectorySnapshot firstBaselineDirectory = RemoteDirectory(firstDirectoryPath);
            firstBaselineDirectory.Node.Id = firstDirectoryId;
            RemoteDirectorySnapshot secondBaselineDirectory = RemoteDirectory(secondDirectoryPath);
            secondBaselineDirectory.Node.Id = secondDirectoryId;
            NodeFileManifestDto firstBaselineFile = RemoteFile(firstDirectoryPath + "/a1", HashText(firstContent), firstFileId,
                firstContent.Length);
            firstBaselineFile.NodeId = firstDirectoryId;
            NodeFileManifestDto secondBaselineFile = RemoteFile(secondDirectoryPath + "/b1", HashText(secondContent), secondFileId,
                secondContent.Length);
            secondBaselineFile.NodeId = secondDirectoryId;
            await InsertDirectoryBaselineAsync(stateStore, firstDirectoryPath, firstBaselineDirectory.Node);
            await InsertDirectoryBaselineAsync(stateStore, secondDirectoryPath, secondBaselineDirectory.Node);
            await InsertBaselineAsync(stateStore, firstDirectoryPath + "/a1", firstBaselineFile.ContentHash,
                firstBaselineFile, firstContent.Length);
            await InsertBaselineAsync(stateStore, secondDirectoryPath + "/b1", secondBaselineFile.ContentHash,
                secondBaselineFile, secondContent.Length);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(materializationMode),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [firstDirectoryPath, localFirstDirectoryPath, secondDirectoryPath, remoteSecondDirectoryPath,
                            firstDirectoryPath + "/a1", firstLocalFilePath, secondDirectoryPath + "/b1", secondLocalFilePath],
                        [],
                        [
                            new LocalPathRename(firstDirectoryPath, localFirstDirectoryPath),
                            new LocalPathRename(secondDirectoryPath + "/b1", secondLocalFilePath),
                        ]),
                });

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { secondLocalFilePath }));
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(remoteDirectories.Creates, Is.Empty);
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(remoteDirectories.Renames, Has.Count.EqualTo(1));
            });
            Assert.That((await stateStore.GetAsync("pair-a", localFirstDirectoryPath))?.RemoteNodeId,
                Is.EqualTo(firstDirectoryId));
            Assert.That((await stateStore.GetAsync("pair-a", secondDirectoryPath))?.RemoteNodeId,
                Is.EqualTo(secondDirectoryId));
            Assert.That((await stateStore.GetAsync("pair-a", "_A/a1m"))?.RemoteFileId,
                Is.EqualTo(firstFileId));
            Assert.That((await stateStore.GetAsync("pair-a", secondLocalFilePath))?.RemoteFileId,
                Is.Not.Null);
            if (materializationMode == SyncPairMaterializationMode.WindowsVirtualFiles)
            {
                Assert.That(placeholders, Is.Not.Null);
                Assert.That(placeholders!.Requests.Select(request => request.RelativePath),
                    Is.EquivalentTo(new[] { secondRemoteFilePath }));
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
            }
            else
            {
                Assert.That(remoteFiles.DownloadCalls, Is.EquivalentTo(new[] { secondFileId }));
            }
        }
    }
}
