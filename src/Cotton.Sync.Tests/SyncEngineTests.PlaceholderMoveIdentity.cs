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
        [Test]
        public async Task RunOnceAsync_FullCheckReportsUntrackedOnlineOnlyFileWithoutReadingIt()
        {
            const string path = "Books/lesson.pdf";
            LocalFileSnapshot target = CloudFilesPlaceholderLocal(path, 100);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new FakeLocalFileScanner(target), new DescendantPathRemoteTreeCrawler(RemoteTree()),
                files, new SqliteSyncStateStore(_databasePath));

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            Assert.That(result.ActionRequiredMessage, Does.Contain(path));
            Assert.That(files.Uploads, Is.Empty);
            Assert.That(files.DownloadCalls, Is.Empty);
        }

        [Test]
        public async Task RunOnceAsync_ReportsMissingOnlineOnlyFileThatCannotHaveMoved()
        {
            const string path = "Books/lesson.pdf";
            NodeFileManifestDto remote = RemoteFile(path, HashText("lesson"));
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, path, remote);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new FakeLocalFileScanner(), new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files, store, remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(new Dictionary<string, Guid>()));

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            Assert.Multiple(() =>
            {
                Assert.That(result.MissingOnlineOnlyPaths, Is.EqualTo(new[] { path }));
                Assert.That(result.DeferredLocalPaths, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task RunOnceAsync_OnlineOnlyMovesWithIdenticalMetadataRequireDistinctFileIds(bool distinct)
        {
            const string oldA = "Archive/A/lesson.pdf";
            const string oldB = "Archive/B/lesson.pdf";
            const string newA = "Books/A/lesson.pdf";
            const string newB = "Books/B/lesson.pdf";
            NodeFileManifestDto first = RemoteFile(oldA, HashText("a"));
            NodeFileManifestDto second = RemoteFile(oldB, HashText("b"));
            LocalFileSnapshot targetA = CloudFilesPlaceholderLocal(newA, first.SizeBytes);
            LocalFileSnapshot targetB = CloudFilesPlaceholderLocal(newB, second.SizeBytes);
            targetA.LastWriteUtc = first.UpdatedAt;
            targetB.LastWriteUtc = second.UpdatedAt;
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, oldA, first);
            await InsertPlaceholderBaselineAsync(store, oldB, second);
            IdentifiedPlaceholderWriter writer = new(new Dictionary<string, Guid>
            {
                [newA] = first.Id,
                [newB] = distinct ? second.Id : first.Id,
            });
            SyncEngine engine = new(new FakeLocalFileScanner(targetB, targetA),
                new DescendantPathRemoteTreeCrawler(RemoteTree(first, second)), files, store,
                remoteFilePlaceholderWriter: writer);

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            Assert.Multiple(() =>
            {
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                if (distinct)
                {
                    Assert.That(files.Moves.Select(move => (move.RelativePath, move.ExistingRemoteFile.Id)),
                        Is.EquivalentTo(new[] { (newA, first.Id), (newB, second.Id) }));
                }
                else
                {
                    Assert.That(files.Moves, Is.Empty);
                }
            });
        }

        [Test]
        public async Task RunOnceAsync_OnlineOnlyMoveDoesNotGuessWhenTargetIdentityIsForeignOrUnavailable()
        {
            const string oldPath = "Archive/lesson.pdf";
            const string newPath = "Books/lesson.pdf";
            NodeFileManifestDto remote = RemoteFile(oldPath, HashText("remote-content"), sizeBytes: 1024);
            LocalFileSnapshot target = CloudFilesPlaceholderLocal(newPath, remote.SizeBytes);
            target.LastWriteUtc = remote.UpdatedAt;
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, oldPath, remote);
            SyncEngine engine = new(
                new FakeLocalFileScanner(target),
                new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files,
                store,
                remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(new Dictionary<string, Guid>()));

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([oldPath, newPath], [oldPath]),
                });

            SyncStateEntry? source = await store.GetAsync("pair-a", oldPath);
            SyncStateEntry? targetState = await store.GetAsync("pair-a", newPath);
            Assert.Multiple(() =>
            {
                Assert.That(files.Moves, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(source, Is.Not.Null);
                Assert.That(targetState, Is.Null);
                Assert.That(result.HasDeferredLocalPaths, Is.True);
                Assert.That(result.DeferredLocalPaths, Does.Contain(oldPath));
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_OnlineOnlyMoveReportedAsDeletionKeepsTheCloudFile(bool full)
        {
            const string oldPath = "Archive/lesson.pdf";
            const string newPath = "Books/lesson.pdf";
            const string deletedPath = "Archive/draft.pdf";
            NodeFileManifestDto moved = RemoteFile(oldPath, HashText("lesson"));
            NodeFileManifestDto deleted = RemoteFile(deletedPath, HashText("drafts"));
            LocalFileSnapshot target = CloudFilesPlaceholderLocal(newPath, moved.SizeBytes);
            target.LastWriteUtc = moved.UpdatedAt;
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, oldPath, moved);
            await InsertPlaceholderBaselineAsync(store, deletedPath, deleted);
            SyncEngine engine = new(
                new FakeLocalFileScanner(target),
                new DescendantPathRemoteTreeCrawler(RemoteTree(moved, deleted)),
                files,
                store,
                remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(new Dictionary<string, Guid>
                {
                    [newPath] = moved.Id,
                }));
            string[] changedPaths = [oldPath, newPath, deletedPath];
            string[] deletedPaths = [oldPath, deletedPath];

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = full
                        ? SyncRunScope.ForFull(changedPaths, deletedPaths, [])
                        : SyncRunScope.ForLocalChangedPaths(changedPaths, deletedPaths),
                });

            SyncStateEntry? movedState = await store.GetAsync("pair-a", newPath);
            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => (move.RelativePath, move.ExistingRemoteFile.Id)),
                    Is.EqualTo(new[] { (newPath, moved.Id) }));
                Assert.That(files.Deletes.Select(delete => delete.NodeFileId), Is.EqualTo(new[] { deleted.Id }));
                Assert.That(movedState?.RemoteFileId, Is.EqualTo(moved.Id));
                Assert.That(result.HasDeferredLocalPaths, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_OnlineOnlyFileMovedAgainDuringTheRemoteMoveIsNotRecreated()
        {
            const string oldPath = "Archive/lesson.pdf";
            const string nextPath = "Books/lesson.pdf";
            const string finalPath = "Notes/lesson.pdf";
            NodeFileManifestDto remote = RemoteFile(oldPath, HashText("lesson"));
            LocalFileSnapshot next = CloudFilesPlaceholderLocal(nextPath, remote.SizeBytes);
            next.LastWriteUtc = remote.UpdatedAt;
            Dictionary<string, Guid> ids = new() { [nextPath] = remote.Id };
            FakeRemoteFileSynchronizer files = new()
            {
                AfterMove = () =>
                {
                    ids.Remove(nextPath);
                    ids[finalPath] = remote.Id;
                },
            };
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, oldPath, remote);
            IdentifiedPlaceholderWriter writer = new(ids);
            SyncEngine engine = new(
                new FakeLocalFileScanner(next),
                new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files,
                store,
                remoteFilePlaceholderWriter: writer);

            await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([oldPath, nextPath], [oldPath]),
                });

            IReadOnlyList<SyncStateEntry> entries = await store.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(writer.Requests, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { nextPath }));
                Assert.That(entries.Select(entry => (entry.RelativePath, entry.RemoteFileId)),
                    Is.EqualTo(new[] { (nextPath, (Guid?)remote.Id) }));
                Assert.That(entries[0].PlaceholderIdentity, Is.Not.Empty);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_OnlineOnlyFileOpenedAfterTheMoveKeepsTheCloudFile(bool renamed)
        {
            const string oldPath = "Archive/lesson.pdf";
            const string newPath = "Books/lesson.pdf";
            NodeFileManifestDto remote = RemoteFile(oldPath, HashText("lesson"));
            LocalFileSnapshot opened = LocalFile(newPath, "lesson");
            remote.SizeBytes = opened.SizeBytes;
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, oldPath, remote);
            SyncEngine engine = new(
                new FakeLocalFileScanner(opened),
                new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files,
                store,
                remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(new Dictionary<string, Guid>()));

            await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = renamed
                        ? SyncRunScope.ForLocalChangedPaths(
                            [oldPath, newPath], [], [new LocalPathRename(oldPath, newPath)])
                        : SyncRunScope.ForLocalChangedPaths([oldPath, newPath], [oldPath]),
                });

            SyncStateEntry? state = await store.GetAsync("pair-a", newPath);
            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => (move.RelativePath, move.ExistingRemoteFile.Id)),
                    Is.EqualTo(new[] { (newPath, remote.Id) }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(state?.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(state?.LocalContentHash, Is.EqualTo(opened.ContentHash));
            });
        }

        [Test]
        public async Task RunOnceAsync_OnlineOnlyMoveDoesNotAdoptForeignPlaceholderIdentity()
        {
            const string oldPath = "Archive/lesson.pdf";
            const string newPath = "Books/lesson.pdf";
            NodeFileManifestDto remote = RemoteFile(oldPath, HashText("remote-content"), sizeBytes: 1024);
            LocalFileSnapshot target = CloudFilesPlaceholderLocal(newPath, remote.SizeBytes);
            target.LastWriteUtc = remote.UpdatedAt;
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, oldPath, remote);
            SyncEngine engine = new(
                new FakeLocalFileScanner(target),
                new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files,
                store,
                remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(new Dictionary<string, Guid>
                {
                    [newPath] = Guid.NewGuid(),
                }));

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([oldPath, newPath], [oldPath]),
                });

            SyncStateEntry? source = await store.GetAsync("pair-a", oldPath);
            SyncStateEntry? targetState = await store.GetAsync("pair-a", newPath);
            Assert.Multiple(() =>
            {
                Assert.That(files.Moves, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(source, Is.Not.Null);
                Assert.That(targetState, Is.Null);
                Assert.That(result.HasDeferredLocalPaths, Is.True);
                Assert.That(result.DeferredLocalPaths, Does.Contain(oldPath));
            });
        }

        [Test]
        public async Task RunOnceAsync_OnlineOnlyCaseOnlyRenamePreservesRemoteIdentity()
        {
            const string oldPath = "Books/readme.md";
            const string newPath = "Books/README.md";
            NodeFileManifestDto remote = RemoteFile(oldPath, HashText("remote-content"));
            LocalFileSnapshot target = CloudFilesPlaceholderLocal(newPath, remote.SizeBytes);
            target.LastWriteUtc = remote.UpdatedAt;
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, oldPath, remote);
            SyncEngine engine = new(
                new FakeLocalFileScanner(target),
                new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files,
                store,
                remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(new Dictionary<string, Guid>
                {
                    [newPath] = remote.Id,
                }));

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? oldState = await store.GetAsync("pair-a", oldPath);
            SyncStateEntry? newState = await store.GetAsync("pair-a", newPath);
            IReadOnlyList<SyncStateEntry> entries = await store.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { newPath }));
                Assert.That(files.Moves[0].ExistingRemoteFile.Id, Is.EqualTo(remote.Id));
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(entries, Has.Count.EqualTo(1));
                Assert.That(entries[0].RelativePath, Is.EqualTo(newPath));
                Assert.That(newState, Is.Not.Null);
                Assert.That(newState!.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(newState.RelativePath, Is.EqualTo(newPath));
                Assert.That(oldState, Is.Not.Null);
                Assert.That(oldState!.RelativePath, Is.EqualTo(newPath));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task RunOnceAsync_AmbiguousPlaceholderMoveProtectsExplicitlyRemovedSourceTree(bool duplicate)
        {
            const string root = "Archive";
            const string source = "Archive/lesson.pdf";
            const string firstPath = "Books/first.pdf";
            const string secondPath = "Books/second.pdf";
            RemoteDirectorySnapshot folder = RemoteDirectory(root);
            folder.HasCompleteChildListing = true;
            NodeFileManifestDto remote = RemoteFile(source, HashText("a"));
            RemoteTreeSnapshot tree = RemoteTree(remote);
            tree.Directories.Add(folder);
            LocalFileSnapshot first = CloudFilesPlaceholderLocal(firstPath, remote.SizeBytes);
            LocalFileSnapshot second = CloudFilesPlaceholderLocal(secondPath, remote.SizeBytes);
            first.LastWriteUtc = remote.UpdatedAt;
            second.LastWriteUtc = remote.UpdatedAt;
            LocalFileSnapshot unrelated = LocalFile("Notes/report.txt", "report");
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, root, folder.Node);
            await InsertPlaceholderBaselineAsync(store, source, remote);
            FakeRemoteFileSynchronizer files = new();
            FakeRemoteDirectorySynchronizer directories = new();
            Dictionary<string, Guid> ids = [];
            if (duplicate)
            {
                ids.Add(firstPath, remote.Id);
                ids.Add(secondPath, remote.Id);
            }

            SyncEngine engine = new(new FakeLocalFileScanner(first, second, unrelated),
                new DescendantPathRemoteTreeCrawler(tree), files, store, remoteDirectories: directories,
                remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(ids));

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [root, source, firstPath, secondPath, unrelated.RelativePath], [root, source]),
                });

            SyncStateEntry? tracked = await store.GetAsync("pair-a", source);
            Assert.Multiple(() =>
            {
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Moves, Is.Empty);
                Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { unrelated.RelativePath }));
                Assert.That(tracked?.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(result.ActionRequiredMessage, Does.Contain(source));
            });
        }
    }
}
