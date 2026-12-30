// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteTrackedDirectoryPreservesLocalFileAsConflict(
            SyncPairMaterializationMode materializationMode)
        {
            const string relativePath = "Shared/item";
            const string childPath = relativePath + "/remote.txt";
            WriteFile(relativePath, "local");
            LocalFileSnapshot local = LocalFile(relativePath, "local");
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory(relativePath);
            NodeFileManifestDto remoteFile = RemoteFile(childPath, HashText("remote"), sizeBytes: 6);
            remoteFile.NodeId = remoteDirectory.Node.Id;
            RemoteTreeSnapshot remoteTree = EmptyRemoteTree();
            remoteTree.Directories.Add(remoteDirectory);
            remoteTree.Files.Add(new RemoteFileSnapshot
            {
                RelativePath = childPath,
                File = remoteFile,
            });
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remoteFile.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror => null,
                SyncPairMaterializationMode.WindowsVirtualFiles => new FakeRemoteFilePlaceholderWriter(),
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(remoteTree),
                remoteFiles,
                stateStore,
                remoteDirectories: new FakeRemoteDirectorySynchronizer(),
                remoteFilePlaceholderWriter: placeholders);
            await InsertDirectoryBaselineAsync(stateStore, relativePath, remoteDirectory.Node);
            await InsertBaselineAsync(stateStore, childPath, remoteFile.ContentHash, remoteFile, remoteFile.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode));

            string childFullPath = Path.Combine(_root, childPath.Replace('/', Path.DirectorySeparatorChar));
            string[] conflictFiles = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            SyncStateEntry? directoryEntry = await stateStore.GetAsync("pair-a", relativePath);
            SyncStateEntry? childEntry = await stateStore.GetAsync("pair-a", childPath);
            Assert.Multiple(() =>
            {
                Assert.That(conflictFiles, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflictFiles.Single()), Is.EqualTo("local"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Conflict));
                Assert.That(directoryEntry?.Kind, Is.EqualTo(SyncEntryKind.Directory));
                Assert.That(childEntry?.Kind, Is.EqualTo(SyncEntryKind.File));
                Assert.That(childEntry?.RemoteContentHash, Is.EqualTo(remoteFile.ContentHash));
            });
            if (materializationMode == SyncPairMaterializationMode.FullMirror)
            {
                Assert.That(await File.ReadAllTextAsync(childFullPath), Is.EqualTo("remote"));
            }
            else
            {
                Assert.That(placeholders, Is.Not.Null);
                Assert.That(placeholders!.Requests.Select(request => request.RelativePath), Does.Contain(childPath));
                Assert.That(File.Exists(childFullPath), Is.False);
            }
        }
    }
}
