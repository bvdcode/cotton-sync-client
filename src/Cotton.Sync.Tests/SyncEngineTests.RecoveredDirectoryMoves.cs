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
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public async Task RunOnceAsync_RecoveryMovesOriginalCloudDirectoryWithUnrelatedChanges(bool occupiedTarget, bool newParent)
        {
            const string source = "Library/Books";
            string target = newParent ? "Archive/Books" : "Books";
            const string child = "Reference";
            const string filename = "book.pdf";
            RemoteDirectorySnapshot library = RemoteDirectory("Library");
            RemoteDirectorySnapshot original = RemoteDirectory(source, library.Node.Id);
            RemoteDirectorySnapshot nested = RemoteDirectory(source + "/" + child, original.Node.Id);
            NodeFileManifestDto file = RemoteFile(source + "/" + child + "/" + filename, HashText("book"), sizeBytes: 4);
            file.NodeId = nested.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.AddRange([library, original, nested]);
            if (occupiedTarget)
            {
                tree.Directories.Add(RemoteDirectory(target));
            }
            LocalFileSnapshot placeholder = CloudFilesPlaceholderLocal(target + "/" + child + "/" + filename, file.SizeBytes);
            placeholder.LastWriteUtc = file.UpdatedAt;
            FakeLocalFileScanner scanner = new(placeholder, LocalFile("new.txt", "new"));
            scanner.Directories.AddRange([LocalDirectory("Library"), LocalDirectory(target), LocalDirectory(target + "/" + child)]);
            if (newParent)
            {
                scanner.Directories.Add(LocalDirectory("Archive"));
            }
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.AddRange([library.Node, original.Node, nested.Node]);
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, "Library", library.Node);
            await InsertDirectoryBaselineAsync(store, source, original.Node);
            await InsertDirectoryBaselineAsync(store, nested.RelativePath, nested.Node);
            await InsertPlaceholderBaselineAsync(store, file.Metadata["relativePath"], file);
            DirectoryIdentityPlaceholderWriter writer = new(new Dictionary<string, Guid>
            {
                [target] = original.Node.Id,
                [target + "/" + child] = nested.Node.Id,
            });
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories, remoteFilePlaceholderWriter: writer);

            SyncRunOptions options = new()
            {
                Scope = SyncRunScope.ForLocalChangedPaths([source, target, "new.txt"], [source]),
            };
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
            if (occupiedTarget)
            {
                Assert.ThrowsAsync<InvalidDataException>(() => engine.RunOnceAsync(pair, options));
                Assert.That(directories.DirectoryMoves, Is.Empty);
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That((await store.GetAsync("pair-a", source))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
                return;
            }
            SyncRunResult result = await engine.RunOnceAsync(pair, options);

            Assert.Multiple(() =>
            {
                Assert.That(directories.Creates, Has.Count.EqualTo(newParent ? 1 : 0));
                Guid expectedParent = newParent ? directories.Creates.Single().ReturnedNode.Id : _remoteRootNodeId;
                Assert.That(directories.DirectoryMoves, Is.EqualTo(new[] { (original.Node.Id, expectedParent) }));
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Moves, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
            });
            Assert.That((await store.GetAsync("pair-a", target))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
            Assert.That((await store.GetAsync("pair-a", target + "/" + child + "/" + filename))?.RemoteFileId, Is.EqualTo(file.Id));
            Assert.That(await store.GetAsync("pair-a", source), Is.Null);
        }

        private class DirectoryIdentityPlaceholderWriter(IReadOnlyDictionary<string, Guid> ids)
            : FakeRemoteFilePlaceholderWriter, ILocalPlaceholderDirectoryIdReader
        {
            public Guid? ReadDirectoryId(SyncPair syncPair, string relativePath) =>
                ids.TryGetValue(relativePath, out Guid id) ? id : null;
        }
    }
}
