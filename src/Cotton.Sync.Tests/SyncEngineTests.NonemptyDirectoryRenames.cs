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
            Assert.That(File.ReadAllText(Path.Combine(_root, targetPath, childPath)), Is.EqualTo(localContent));
        }
    }
}
