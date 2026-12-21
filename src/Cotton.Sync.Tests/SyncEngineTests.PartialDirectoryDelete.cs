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
        public void ScopedDeleteGroupsNestedCandidatesWithoutHoldingAFolderWithASimilarPrefix()
        {
            RemoteDirectorySnapshot archive = RemoteDirectory("Archive");
            RemoteDirectorySnapshot nested = RemoteDirectory("Archive/Nested", archive.Node.Id);
            RemoteDirectorySnapshot archived = RemoteDirectory("Archived");
            LocalFileSnapshot local = LocalFile("Archive/Nested/keep.txt", "keep");
            RemoteDirectorySnapshot[] folders = [archive, nested, archived];
            Dictionary<string, SyncStateEntry> tracked = folders.ToDictionary(folder => SyncPath.ToKey(folder.RelativePath),
                folder => new SyncStateEntry { RelativePath = folder.RelativePath, RemoteNodeId = folder.Node.Id });
            ScopedVirtualFilesDirectoryDeleteContext tree = new(
                new Dictionary<string, LocalDirectorySnapshot>(),
                folders.ToDictionary(folder => SyncPath.ToKey(folder.RelativePath)),
                new Dictionary<string, LocalFileSnapshot> { [SyncPath.ToKey(local.RelativePath)] = local },
                new Dictionary<string, RemoteFileSnapshot>(),
                tracked,
                new Dictionary<string, SyncStateEntry>());
            string[] deleted = folders.Select(folder => folder.RelativePath).ToArray();

            SyncRunResult result = new();
            ScopedVirtualFilesDirectoryDeletePlan? plan = ScopedVirtualFilesDirectoryDeletePlanner.Build(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles), result,
                new SyncRunOptions { Scope = SyncRunScope.ForLocalChangedPaths(deleted, deleted) }, tree);

            Assert.That(plan, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(plan!.RootPaths, Is.EqualTo(new[] { archived.RelativePath }));
                Assert.That(plan.HeldKeys, Is.EquivalentTo(new[] { SyncPath.ToKey(archive.RelativePath), SyncPath.ToKey(nested.RelativePath) }));
                Assert.That(result.Activities, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task RunOnceAsync_FullCheckNeverTrashesAReplacementDirectoryAtTheOldPath()
        {
            const string root = "Archive";
            RemoteDirectorySnapshot original = RemoteDirectory(root);
            RemoteDirectorySnapshot replacement = RemoteDirectory(root);
            replacement.Node.Id = Guid.NewGuid();
            RemoteTreeSnapshot tree = RemoteTree();
            tree.Directories.Add(replacement);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, root, original.Node);
            FakeRemoteDirectorySynchronizer directories = new();
            SyncEngine engine = new(new FakeLocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree),
                new FakeRemoteFileSynchronizer(), store, remoteDirectories: directories);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            Assert.That(directories.Deletes, Is.Empty);
            Assert.That(result.ActionRequiredMessage, Does.Contain(root));
        }

        [TestCase(true, false, true)]
        [TestCase(false, false, false)]
        [TestCase(null, false, false)]
        [TestCase(true, true, false)]
        public async Task RunOnceAsync_PartialRemovalRequiresACompleteListingAndTrash(
            bool? completeListing, bool permanent, bool canTrash)
        {
            const string root = "Archive";
            const string remaining = "Archive/remaining.bin";
            const string removed = "Archive/Old/removed.bin";
            RemoteDirectorySnapshot folder = RemoteDirectory(root);
            folder.HasCompleteChildListing = completeListing;
            RemoteDirectorySnapshot old = RemoteDirectory("Archive/Old", folder.Node.Id);
            NodeFileManifestDto file = RemoteFile(remaining, HashText("remaining"));
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, root, folder.Node);
            await InsertDirectoryBaselineAsync(store, old.RelativePath, old.Node);
            await InsertPlaceholderBaselineAsync(store, removed, RemoteFile(removed, HashText("old")));
            await InsertPlaceholderBaselineAsync(store, remaining, file);
            FakeRemoteDirectorySynchronizer directories = new();
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new FakeLocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree),
                files, store, remoteDirectories: directories);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([root, removed], [removed, root]),
                    DeleteRemotePermanently = permanent,
                    MaximumRemoteDeletesPerRun = 1,
                });

            IReadOnlyList<SyncStateEntry> state = await store.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(directories.Deletes, Has.Count.EqualTo(canTrash ? 1 : 0));
                Assert.That(directories.Deletes.All(call => call == (folder.Node.Id, false)), Is.True);
                Assert.That(state, Has.Count.EqualTo(canTrash ? 0 : 4));
                Assert.That(result.RequiresUserAction, Is.EqualTo(!canTrash));
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_MissingOnlineFileDoesNotBlockUnrelatedUploads(bool full)
        {
            const string source = "Archive/original.bin";
            NodeFileManifestDto remote = RemoteFile(source, HashText("original"), sizeBytes: 8);
            LocalFileSnapshot possibleMove = LocalFile("renamed.bin", "original");
            LocalFileSnapshot unrelated = LocalFile("Notes/new.txt", "different");
            FakeLocalFileScanner scanner = new(possibleMove, unrelated);
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, source, remote);
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(RemoteTree(remote)), files, store);
            SyncRunScope scope = full ? SyncRunScope.Full :
                SyncRunScope.ForLocalChangedPaths([source, possibleMove.RelativePath, unrelated.RelativePath]);

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { Scope = scope });

            Assert.Multiple(() =>
            {
                Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { unrelated.RelativePath }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Moves, Is.Empty);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_UnconfirmedDirectoryDeletePreservesChildrenAndUploadsOtherFiles(bool changed)
        {
            const string root = "Archive";
            const string first = "Archive/first.bin";
            const string second = "Archive/second.bin";
            RemoteDirectorySnapshot folder = RemoteDirectory(root);
            NodeFileManifestDto tracked = RemoteFile(first, HashText("tracked"));
            NodeFileManifestDto original = RemoteFile(second, HashText("old"));
            NodeFileManifestDto updated = RemoteFile(second, HashText("new"), original.Id);
            RemoteTreeSnapshot tree = RemoteTree(tracked, updated);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, root, folder.Node);
            await InsertPlaceholderBaselineAsync(store, first, tracked);
            if (changed)
            {
                await InsertPlaceholderBaselineAsync(store, second, original);
            }
            LocalFileSnapshot unrelated = LocalFile("Notes/new.txt", "unrelated");
            FakeRemoteFileSynchronizer files = new();
            FakeRemoteDirectorySynchronizer directories = new();
            SyncEngine engine = new(new FakeLocalFileScanner(unrelated), new DescendantPathRemoteTreeCrawler(tree),
                files, store, remoteDirectories: directories, remoteFilePlaceholderWriter: new FakeRemoteFilePlaceholderWriter());

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([root, first, unrelated.RelativePath], [first, root]),
                });

            Assert.Multiple(() =>
            {
                Assert.That(result.ActionRequiredMessage, Does.Contain(root).And.Contain(second));
                Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { unrelated.RelativePath }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
            });
        }
    }
}
