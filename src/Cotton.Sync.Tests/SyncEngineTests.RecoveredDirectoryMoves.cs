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
        [TestCase(false, false, null)]
        [TestCase(true, false, null)]
        [TestCase(false, true, null)]
        [TestCase(false, false, "Books")]
        [TestCase(false, false, "Books/Reference")]
        [TestCase(true, false, "Books")]
        public async Task RunOnceAsync_RecoveryMovesOriginalCloudDirectoryWithUnrelatedChanges(
            bool occupiedTarget, bool newParent, string? destinationEvent)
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
            DescendantPathRemoteTreeCrawler crawler = new(tree);
            SyncEngine engine = new(scanner, crawler, files, store,
                remoteDirectories: directories, remoteFilePlaceholderWriter: writer);

            SyncRunOptions options = new()
            {
                Scope = destinationEvent is not null
                    ? SyncRunScope.ForLocalChangedPaths([destinationEvent, "new.txt"])
                    : SyncRunScope.ForLocalChangedPaths([source, target, "new.txt"], [source]),
            };
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
            if (occupiedTarget)
            {
                Assert.ThrowsAsync<InvalidDataException>(() => engine.RunOnceAsync(pair, options));
                Assert.That(directories.Creates, Is.Empty);
                Assert.That(directories.DirectoryMoves, Is.Empty);
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That((await store.GetAsync("pair-a", source))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
                return;
            }
            SyncRunResult result = await engine.RunOnceAsync(pair, options);

            Assert.Multiple(() =>
            {
                Assert.That(crawler.FullCrawlCalls, Is.Zero);
                Assert.That(crawler.PathCrawlCalls, Is.EqualTo(destinationEvent is not null ? 2 : 1));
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

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public async Task RunOnceAsync_UnresolvedMovePreservesBothLocationsBeforeReconciliation(bool full, bool occupied)
        {
            const string source = "Library/Books/Reference";
            const string target = "Books/Reference";
            RemoteDirectorySnapshot original = RemoteDirectory(source);
            RemoteDirectorySnapshot destination = RemoteDirectory(target);
            RemoteTreeSnapshot tree = RemoteTree();
            FakeLocalFileScanner scanner = new();
            scanner.Directories.AddRange([LocalDirectory("Books"), LocalDirectory(target)]);
            FakeRemoteDirectorySynchronizer directories = new();
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, source, original.Node);
            if (occupied)
            {
                tree.Directories.Add(destination);
                await InsertDirectoryBaselineAsync(store, target, destination.Node);
            }

            DirectoryIdentityPlaceholderWriter writer = new(new Dictionary<string, Guid> { [target] = original.Node.Id });
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories, remoteFilePlaceholderWriter: writer);
            SyncRunOptions options = new()
            {
                Scope = full ? SyncRunScope.Full : SyncRunScope.ForLocalChangedPaths([target]),
            };
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
            if (occupied)
            {
                SyncRunResult result = await engine.RunOnceAsync(pair, options);
                Assert.That(result.RequiresUserAction, Is.True);
                Assert.That(result.ActionRequiredMessage, Is.EqualTo(
                    VirtualFileUserFacingCopy.CreateFolderMoveConflictMessage("Library/Books", "Books")));
                Assert.That(result.Activities.Single().Kind, Is.EqualTo(SyncActivityKind.Skipped));
            }
            else
            {
                InvalidDataException? failure = Assert.ThrowsAsync<InvalidDataException>(() =>
                    engine.RunOnceAsync(pair, options));
                Assert.That(failure!.Message, Does.Contain(target).And.Not.Contain(source));
            }
            Assert.Multiple(() =>
            {
                Assert.That(directories.Creates, Is.Empty);
                Assert.That(directories.DirectoryMoves, Is.Empty);
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
            });
            Assert.That((await store.GetAsync("pair-a", source))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
            Assert.That((await store.GetAsync("pair-a", target))?.RemoteNodeId, Is.EqualTo(occupied ? destination.Node.Id : (Guid?)null));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task RunOnceAsync_DoesNotMoveWhenSourceStillExistsOrDestinationChangesDuringVerification(bool sourceExists)
        {
            const string source = "Library/Books";
            const string target = "Books";
            RemoteDirectorySnapshot library = RemoteDirectory("Library");
            RemoteDirectorySnapshot original = RemoteDirectory(source, library.Node.Id);
            RemoteTreeSnapshot tree = RemoteTree();
            tree.Directories.AddRange([library, original]);
            FakeLocalFileScanner scanner = new();
            scanner.Directories.AddRange([LocalDirectory("Library"), LocalDirectory(target)]);
            if (sourceExists)
            {
                scanner.Directories.Add(LocalDirectory(source));
            }
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, source, original.Node);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(original.Node);
            Dictionary<string, Guid> ids = new() { [target] = original.Node.Id };
            if (sourceExists)
            {
                ids[source] = original.Node.Id;
            }
            DirectoryIdentityPlaceholderWriter writer = new(ids)
            {
                ChangeAfterRead = !sourceExists,
            };
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(tree), new FakeRemoteFileSynchronizer(),
                store, remoteDirectories: directories, remoteFilePlaceholderWriter: writer);
            SyncRunOptions options = new() { Scope = SyncRunScope.ForLocalChangedPaths([target]) };

            Type expected = sourceExists ? typeof(InvalidDataException) : typeof(LocalFolderMovedException);
            Assert.ThrowsAsync(expected, () =>
                engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), options));
            Assert.That(directories.DirectoryMoves, Is.Empty);
            Assert.That(directories.Creates, Is.Empty);
            Assert.That(directories.Deletes, Is.Empty);
            Assert.That((await store.GetAsync("pair-a", source))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
            Assert.That(await store.GetAsync("pair-a", target), Is.Null);
        }

        private class DirectoryIdentityPlaceholderWriter(IReadOnlyDictionary<string, Guid> ids)
            : FakeRemoteFilePlaceholderWriter, ILocalPlaceholderDirectoryIdReader
        {
            private bool _read;
            public bool ChangeAfterRead { get; init; }

            public Guid? ReadDirectoryId(SyncPair syncPair, string relativePath)
            {
                if (!ids.TryGetValue(relativePath, out Guid id))
                {
                    return null;
                }
                if (ChangeAfterRead && _read)
                {
                    return Guid.NewGuid();
                }
                _read = true;
                return id;
            }
        }
    }
}
