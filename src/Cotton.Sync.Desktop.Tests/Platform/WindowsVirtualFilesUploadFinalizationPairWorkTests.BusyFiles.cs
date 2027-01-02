// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Activities;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesUploadFinalizationPairWorkTests
    {
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public async Task RunOnceAsync_FileSavedAgainAfterUploadIsRetriedWithoutHoldingOtherFiles(
            bool inUse,
            bool hasEarlierPendingFile)
        {
            const string changed = "Docs/a.txt";
            const string completed = "Notes/b.txt";
            const string locked = "Docs/locked.txt";
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher publisher = new();
            PublishingSyncPairWork inner = new(publisher, changed)
            {
                AdditionalUploadedPaths = [completed],
                Failure = hasEarlierPendingFile
                    ? new LocalFilesPendingException(locked, SyncRunRequest.ForLocalChangedPaths([locked]), "In use.")
                    : null,
            };
            FakeSyncStateStore store = new();
            store.UpsertFile(syncPair, changed);
            store.UpsertFile(syncPair, completed);
            RecordingCloudFilesAdapter adapter = new();
            adapter.FileFailures.Add(changed, new LocalFileUnavailableException(
                changed, Path.Combine(syncPair.LocalRootPath, "Docs", "a.txt"), new IOException("In use."), inUse));
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, publisher, store, adapter);

            LocalFilesPendingException? pending = Assert.ThrowsAsync<LocalFilesPendingException>(
                () => work.RunOnceAsync(syncPair, SyncRunRequest.Full));

            SyncStateEntry? changedState = await store.GetAsync(syncPair.Id.ToString("D"), changed);
            SyncStateEntry? completedState = await store.GetAsync(syncPair.Id.ToString("D"), completed);
            string[] retriedPaths = hasEarlierPendingFile ? [changed, locked] : [changed];
            Assert.Multiple(() =>
            {
                Assert.That(pending?.RetryRequest.LocalChangedPaths, Is.EquivalentTo(retriedPaths));
                Assert.That(pending?.RetryRequest.IsFull, Is.False);
                Assert.That(changedState!.PlaceholderIdentity, Is.Null);
                Assert.That(completedState!.PlaceholderIdentity, Is.Not.Empty);
                Assert.That(adapter.InSyncPaths, Does.Contain(completed).And.Not.Contain("Docs"));
                Assert.That(adapter.SyncRootInSyncPairs, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_PassInterruptedByMovedFolder_RetriesNewFolderWithoutMarkingIt()
        {
            const string folder = "Archive/New";
            const string completed = "Notes/b.txt";
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher publisher = new();
            PublishingSyncPairWork inner = new(publisher, folder)
            {
                AdditionalUploadedPaths = [completed],
                Failure = new LocalFilesPendingException(
                    "Other", SyncRunRequest.ForLocalChangedPaths(["Other"]), "Moved.", new LocalFolderMovedException("Other")),
            };
            FakeSyncStateStore store = new();
            store.UpsertDirectory(syncPair, "Archive", Guid.NewGuid());
            store.UpsertDirectory(syncPair, folder, Guid.NewGuid());
            store.UpsertFile(syncPair, completed);
            RecordingCloudFilesAdapter adapter = new();
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, publisher, store, adapter);

            LocalFilesPendingException? pending = Assert.ThrowsAsync<LocalFilesPendingException>(
                () => work.RunOnceAsync(syncPair, SyncRunRequest.Full));

            SyncStateEntry? completedState = await store.GetAsync(syncPair.Id.ToString("D"), completed);
            Assert.Multiple(() =>
            {
                Assert.That(pending?.RetryRequest.LocalChangedPaths, Is.EquivalentTo(new[] { "Other", folder }));
                Assert.That(adapter.DirectoryPlaceholders, Is.Empty);
                Assert.That(adapter.InSyncPaths, Does.Not.Contain(folder));
                Assert.That(completedState!.PlaceholderIdentity, Is.Not.Empty);
            });
        }
    }
}
