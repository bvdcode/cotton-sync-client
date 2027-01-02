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
    }
}
