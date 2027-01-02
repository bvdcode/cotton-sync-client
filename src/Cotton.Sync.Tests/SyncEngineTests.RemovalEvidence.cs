// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        public async Task RunOnceAsync_FileIsRenamedAgainBeforeItsEventArrives_KeepsTheCloudFile(
            SyncPairMaterializationMode mode)
        {
            (SyncRunResult result, FakeRemoteFileSynchronizer files) = await RunMissingFileAsync(
                mode, SyncRunScope.ForLocalChangedPaths(["draft.txt", "plan.txt"], [], [new("draft.txt", "plan.txt")]));

            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { "draft.txt" }));
            });
        }

        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        public async Task RunOnceAsync_RenamedFileIsDeleted_DeletesTheCloudFile(SyncPairMaterializationMode mode)
        {
            (SyncRunResult result, FakeRemoteFileSynchronizer files) = await RunMissingFileAsync(
                mode, SyncRunScope.ForLocalChangedPaths(
                    ["draft.txt", "plan.txt"], ["plan.txt"], [new("draft.txt", "plan.txt")]));

            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes, Has.Count.EqualTo(1));
                Assert.That(result.HasDeferredLocalPaths, Is.False);
            });
        }

        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        public async Task RunOnceAsync_ChangedFileIsMissingWithoutDeletion_KeepsTheCloudFile(
            SyncPairMaterializationMode mode)
        {
            (_, FakeRemoteFileSynchronizer files) = await RunMissingFileAsync(
                mode, SyncRunScope.ForLocalChangedPaths(["draft.txt"]));

            Assert.That(files.Deletes, Is.Empty);
        }

        private async Task<(SyncRunResult Result, FakeRemoteFileSynchronizer Files)> RunMissingFileAsync(
            SyncPairMaterializationMode mode, SyncRunScope scope)
        {
            NodeFileManifestDto remote = RemoteFile("draft.txt", HashText("draft"), sizeBytes: 5);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertBaselineAsync(store, "draft.txt", remote.ContentHash, remote, 5);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files, store);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode), new SyncRunOptions { Scope = scope });
            return (result, files);
        }

        [Test]
        public async Task RunOnceAsync_FolderNameIsReused_KeepsTheFilesOfTheNewFolder()
        {
            const string path = "Drafts/plan.txt";
            WriteFile("Drafts/other.txt", "other");
            NodeFileManifestDto file = RemoteFile(path, HashText("plan"), sizeBytes: 4);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertBaselineAsync(store, path, file.ContentHash, file, 4);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(RemoteTree(file)), files, store);

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(["Drafts", "Books", path], ["Books"], [new("Drafts", "Books")]),
            });

            Assert.That(files.Deletes, Is.Empty);
        }

        [Test]
        public async Task RunOnceAsync_RenamedFileLeavesWithItsFolder_MovesItInTheCloud()
        {
            const string oldPath = "Drafts/plan.txt";
            const string renamedPath = "Drafts/final.txt";
            const string newPath = "Books/final.txt";
            WriteFile(newPath, "plan");
            NodeFileManifestDto file = RemoteFile(oldPath, HashText("plan"), sizeBytes: 4);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertBaselineAsync(store, oldPath, file.ContentHash, file, 4);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(RemoteTree(file)), files, store);

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [oldPath, renamedPath, "Drafts", "Books"], ["Drafts"], [new(oldPath, renamedPath)]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { newPath }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
            });
        }
    }
}
