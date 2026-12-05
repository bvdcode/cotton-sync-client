// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteDirectoryRename_UsesPlaceholderObserverOnlyForVirtualFiles(
            SyncPairMaterializationMode mode)
        {
            const string sourcePath = "Original";
            const string targetPath = "Renamed";
            Directory.CreateDirectory(Path.Combine(_root, sourcePath, "Nested"));
            RemoteDirectorySnapshot original = RemoteDirectory(sourcePath);
            RemoteDirectorySnapshot child = RemoteDirectory(sourcePath + "/Nested", original.Node.Id);
            RemoteDirectorySnapshot renamed = RemoteDirectory(targetPath);
            renamed.Node.Id = original.Node.Id;
            RemoteDirectorySnapshot renamedChild = RemoteDirectory(targetPath + "/Nested", original.Node.Id);
            renamedChild.Node.Id = child.Node.Id;
            RemoteTreeSnapshot tree = EmptyRemoteTree();
            tree.Directories.AddRange([renamed, renamedChild]);
            FakeLocalFileScanner scanner = new()
            {
                Directories = { LocalDirectory(sourcePath), LocalDirectory(sourcePath + "/Nested") },
            };
            FakeRemoteFilePlaceholderWriter observer = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(tree),
                new FakeRemoteFileSynchronizer(), stateStore, remoteFilePlaceholderWriter: observer);
            await InsertDirectoryBaselineAsync(stateStore, sourcePath, original.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourcePath + "/Nested", child.Node);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode));

            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(Path.Combine(_root, targetPath, "Nested")), Is.True);
                Assert.That(Directory.Exists(Path.Combine(_root, sourcePath)), Is.False);
                switch (mode)
                {
                    case SyncPairMaterializationMode.FullMirror:
                        Assert.That(observer.CompletedDirectoryTreeRequests, Is.Empty);
                        break;
                    case SyncPairMaterializationMode.WindowsVirtualFiles:
                        Assert.That(observer.CompletedDirectoryTreeRequests, Has.Count.EqualTo(1));
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
                }
                Assert.That(result.RequiresUserAction, Is.False);
            });
            Assert.That((await stateStore.GetAsync("pair-a", targetPath))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
            Assert.That((await stateStore.GetAsync("pair-a", targetPath + "/Nested"))?.RemoteNodeId, Is.EqualTo(child.Node.Id));
        }
    }
}
