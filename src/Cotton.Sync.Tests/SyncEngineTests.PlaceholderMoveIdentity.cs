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
