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
        [TestCase(SyncPlaceholderHydrationState.Hydrated, false)]
        [TestCase(SyncPlaceholderHydrationState.Hydrated, true)]
        [TestCase(SyncPlaceholderHydrationState.RemoteOnly, false)]
        [TestCase(SyncPlaceholderHydrationState.RemoteOnly, true)]
        public async Task RunOnceAsync_FolderMovesDuringFullScan_KeepsItInTheCloud(
            SyncPlaceholderHydrationState hydration, bool deletionReported)
        {
            WriteFile("Books/plan.txt", "plan");
            RemoteDirectorySnapshot folder = RemoteDirectory("Drafts");
            NodeFileManifestDto file = RemoteFile("Drafts/plan.txt", HashText("plan"), sizeBytes: 4);
            file.NodeId = folder.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, "Drafts", folder.Node);
            await InsertBaselineAsync(store, "Drafts/plan.txt", file.ContentHash, file, 4);
            SyncStateEntry tracked = (await store.GetAsync("pair-a", "Drafts/plan.txt"))!;
            tracked.PlaceholderHydrationState = hydration;
            await store.UpsertAsync(tracked);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            LateFolderScanner scanner = new("Books");
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { ["Books"] = folder.Node.Id }));
            SyncRunOptions options = new()
            {
                AllowInitialVirtualFilesStreaming = false,
                Scope = deletionReported ? SyncRunScope.ForFull(["Drafts"], ["Drafts"], []) : SyncRunScope.Full,
            };
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);

            Assert.That(async () => await engine.RunOnceAsync(pair, options), Throws.TypeOf<LocalFolderMovedException>());
            await engine.RunOnceAsync(pair, options);

            SyncStateEntry? moved = await store.GetAsync("pair-a", "Books/plan.txt");
            Assert.Multiple(() =>
            {
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(directories.Renames, Is.EqualTo(new[] { (folder.Node.Id, "Books") }));
                Assert.That(moved?.RemoteFileId, Is.EqualTo(file.Id));
            });
        }

        [TestCase(SyncPlaceholderHydrationState.Hydrated)]
        [TestCase(SyncPlaceholderHydrationState.RemoteOnly)]
        public async Task RunOnceAsync_MovedFolderMovesAgainBeforeThePass_KeepsItInTheCloud(SyncPlaceholderHydrationState hydration)
        {
            WriteFile("Books/plan.txt", "plan");
            RemoteDirectorySnapshot folder = RemoteDirectory("Drafts");
            NodeFileManifestDto file = RemoteFile("Drafts/plan.txt", HashText("plan"), sizeBytes: 4);
            file.NodeId = folder.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(folder);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, "Drafts", folder.Node);
            await InsertBaselineAsync(store, "Drafts/plan.txt", file.ContentHash, file, 4);
            SyncStateEntry tracked = (await store.GetAsync("pair-a", "Drafts/plan.txt"))!;
            tracked.PlaceholderHydrationState = hydration;
            await store.UpsertAsync(tracked);
            FakeRemoteDirectorySynchronizer directories = new();
            directories.ExistingDirectories.Add(folder.Node);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new MarkedFolderScanner("Books"), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { ["Books"] = folder.Node.Id }));
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
            string[] changed = ["Drafts", "Archive"];

            LocalFolderMovedException? moved = Assert.ThrowsAsync<LocalFolderMovedException>(async () =>
                await engine.RunOnceAsync(pair, new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(changed, ["Drafts"]),
                }));
            await engine.RunOnceAsync(pair, new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([.. changed, moved!.RelativePath], ["Drafts"]),
            });

            SyncStateEntry? current = await store.GetAsync("pair-a", "Books/plan.txt");
            Assert.Multiple(() =>
            {
                Assert.That(directories.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(directories.Renames, Is.EqualTo(new[] { (folder.Node.Id, "Books") }));
                Assert.That(current?.RemoteFileId, Is.EqualTo(file.Id));
            });
        }

        [Test]
        public async Task RunOnceAsync_MarkedFolderIsNotTracked_UploadsItsContents()
        {
            WriteFile("Books/plan.txt", "plan");
            WriteFile("Books/Notes/idea.txt", "idea");
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new MarkedFolderScanner("Books"), new DescendantPathRemoteTreeCrawler(RemoteTree()), files,
                new SqliteSyncStateStore(_databasePath), remoteDirectories: new FakeRemoteDirectorySynchronizer(),
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(
                    new Dictionary<string, Guid> { ["Books"] = Guid.NewGuid() }));

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(["Books"]),
            });

            Assert.That(files.Uploads.Select(upload => upload.RelativePath),
                Is.EquivalentTo(new[] { "Books/plan.txt", "Books/Notes/idea.txt" }));
        }
    }
}
