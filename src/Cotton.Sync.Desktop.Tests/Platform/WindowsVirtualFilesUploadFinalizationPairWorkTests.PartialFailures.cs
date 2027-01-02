// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Activities;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesUploadFinalizationPairWorkTests
    {
        [TestCase(0)]
        [TestCase(2)]
        [TestCase(3)]
        public async Task RunOnceAsync_FileRemovedDuringFinalizationDoesNotBlockOtherTransfers(int nativeError)
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher publisher = new();
            const string removed = "Archive/lesson.mp4";
            const string retained = "Notes/report.txt";
            PublishingSyncPairWork inner = new(publisher, removed) { AdditionalUploadedPaths = [retained] };
            FakeSyncStateStore store = new();
            store.UpsertFile(syncPair, removed);
            store.UpsertFile(syncPair, retained);
            RecordingCloudFilesAdapter adapter = new();
            adapter.FileFailures.Add(removed, nativeError == 0
                ? new FileNotFoundException("File moved", removed)
                : new WindowsCloudFilesNativeException("CreateFile", unchecked((int)0x80070000) | nativeError));
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, publisher, store, adapter);

            await work.RunOnceAsync(syncPair, SyncRunRequest.Full);

            SyncStateEntry? previous = await store.GetAsync(syncPair.Id.ToString("D"), removed);
            SyncStateEntry? completed = await store.GetAsync(syncPair.Id.ToString("D"), retained);
            Assert.Multiple(() =>
            {
                Assert.That(previous, Is.Not.Null);
                Assert.That(previous!.PlaceholderIdentity, Is.Null);
                Assert.That(completed!.PlaceholderIdentity, Is.Not.Empty);
                Assert.That(adapter.InSyncPaths, Is.EquivalentTo(new[] { retained, "Notes" }));
                Assert.That(adapter.SyncRootInSyncPairs, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_UploadedFolderWasMovedAgain_FinishesTheOtherFiles()
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher publisher = new();
            const string retained = "Notes/report.txt";
            PublishingSyncPairWork inner = new(publisher, "Archive") { AdditionalUploadedPaths = [retained] };
            FakeSyncStateStore store = new();
            store.UpsertFile(syncPair, retained);
            RecordingCloudFilesAdapter adapter = new();
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, publisher, store, adapter);

            await work.RunOnceAsync(syncPair, SyncRunRequest.Full);

            Assert.That(adapter.InSyncPaths, Is.EquivalentTo(new[] { retained, "Notes" }));
            Assert.That(adapter.SyncRootInSyncPairs, Is.Empty);
        }

        [Test]
        public async Task RunOnceAsync_PendingParentDoesNotCountAsFinalized()
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher publisher = new();
            const string parent = "Library/Archive";
            const string path = parent + "/lesson.mp4";
            PublishingSyncPairWork inner = new(publisher, path);
            FakeSyncStateStore store = new();
            store.UpsertFile(syncPair, path);
            store.UpsertDirectory(syncPair, parent, Guid.NewGuid());
            store.UpsertDirectory(syncPair, "Library", Guid.NewGuid());
            RecordingCloudFilesAdapter adapter = new() { DirectoryComplete = false };
            RecordingRunProgressPublisher progress = new();
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, publisher, store, adapter, runProgressPublisher: progress);

            await work.RunOnceAsync(syncPair, SyncRunRequest.Full);

            Assert.Multiple(() =>
            {
                Assert.That(adapter.InSyncPaths, Is.EqualTo(new[] { path }));
                Assert.That(adapter.DirectoryPlaceholders.Select(directory => directory.RelativePath), Is.EqualTo(new[] { parent }));
                Assert.That(adapter.SyncRootInSyncPairs, Is.Empty);
                Assert.That(progress.Progress.Last().FilesCompleted, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task RunOnceAsync_ParentRemovedAfterFileFinalizationIsNotMarkedInSync()
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher publisher = new();
            const string path = "Archive/lesson.mp4";
            PublishingSyncPairWork inner = new(publisher, path);
            FakeSyncStateStore store = new();
            store.UpsertFile(syncPair, path);
            store.UpsertDirectory(syncPair, "Archive", Guid.NewGuid());
            RecordingCloudFilesAdapter adapter = new() { DirectoryException = new DirectoryNotFoundException() };
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, publisher, store, adapter);

            await work.RunOnceAsync(syncPair, SyncRunRequest.Full);

            Assert.That(adapter.InSyncPaths, Is.EquivalentTo(new[] { path }));
            Assert.That(adapter.SyncRootInSyncPairs, Is.Empty);
        }

        [Test]
        public async Task RunOnceAsync_FileSystemLimitationFinalizesOtherFilesAndKeepsFailedStateForRetry()
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher activityPublisher = new();
            PublishingSyncPairWork inner = new(activityPublisher, "Docs/a.mp4")
            {
                AdditionalUploadedPaths = ["Docs/b.txt", "Docs/c.mp4"],
            };
            FakeSyncStateStore stateStore = new();
            foreach (string path in new[] { "Docs/a.mp4", "Docs/b.txt", "Docs/c.mp4" })
            {
                stateStore.UpsertFile(syncPair, path);
            }

            RecordingCloudFilesAdapter cloudFiles = new();
            cloudFiles.FileFailures.Add("Docs/a.mp4", new WindowsCloudFilesNativeException("CfConvertToPlaceholder", unchecked((int)0x80070299)));
            cloudFiles.FileFailures.Add("Docs/c.mp4", new WindowsCloudFilesNativeException("CfConvertToPlaceholder", unchecked((int)0x80070299)));
            RecordingRunProgressPublisher progress = new();
            WindowsVirtualFilesUploadFinalizationPairWork work = new(
                inner, activityPublisher, stateStore, cloudFiles, runProgressPublisher: progress);

            SyncActionRequiredException? failure = Assert.ThrowsAsync<SyncActionRequiredException>(
                async () => await work.RunOnceAsync(syncPair, SyncRunRequest.Full));
            SyncStateEntry? failedState = await stateStore.GetAsync(syncPair.Id.ToString("D"), "Docs/a.mp4");
            SyncStateEntry? completedState = await stateStore.GetAsync(syncPair.Id.ToString("D"), "Docs/b.txt");
            Assert.Multiple(() =>
            {
                Assert.That(failure!.Message, Does.Contain("Docs/a.mp4").And.Contain("Docs/c.mp4").And.Contain("0x80070299"));
                Assert.That(VirtualFileUserFacingCopy.IsMetadataIncompleteMessage(failure.Message), Is.True);
                Assert.That(cloudFiles.InSyncPaths, Is.EqualTo(new[] { "Docs/b.txt" }));
                Assert.That(cloudFiles.SyncRootInSyncPairs, Is.Empty);
                Assert.That(cloudFiles.DirectoryPlaceholders, Is.Empty);
                Assert.That(failedState!.PlaceholderIdentity, Is.Null);
                Assert.That(completedState!.PlaceholderIdentity, Is.Not.Empty);
                Assert.That(progress.Progress.Last().IsCompleted, Is.True);
                Assert.That(progress.Progress.Last().FilesCompleted, Is.EqualTo(1));
            });

            cloudFiles.FileFailures.Clear();
            await work.RunOnceAsync(syncPair, SyncRunRequest.Full);
            failedState = await stateStore.GetAsync(syncPair.Id.ToString("D"), "Docs/a.mp4");
            Assert.That(failedState!.PlaceholderIdentity, Is.Not.Empty);
            Assert.That(cloudFiles.SyncRootInSyncPairs, Has.Count.EqualTo(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task RunOnceAsync_PartialSyncFailureFinalizesCompletedTransfersWithoutAcknowledgingSuccess(bool hasFinalizationFailure)
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher activityPublisher = new();
            SyncActionRequiredException originalFailure = new("Another item requires review.");
            PublishingSyncPairWork inner = new(activityPublisher, "Docs/report.txt") { Failure = originalFailure };
            FakeSyncStateStore stateStore = new();
            stateStore.UpsertFile(syncPair, "Docs/report.txt");
            RecordingCloudFilesAdapter cloudFiles = new();
            if (hasFinalizationFailure)
            {
                cloudFiles.FileFailures.Add("Docs/report.txt", new WindowsCloudFilesNativeException("CfConvertToPlaceholder", unchecked((int)0x80070299)));
            }

            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, activityPublisher, stateStore, cloudFiles);

            SyncActionRequiredException? failure = Assert.ThrowsAsync<SyncActionRequiredException>(
                async () => await work.RunOnceAsync(syncPair, SyncRunRequest.Full));
            SyncStateEntry? state = await stateStore.GetAsync(syncPair.Id.ToString("D"), "Docs/report.txt");
            Assert.That(failure!.Message, Does.Contain(originalFailure.Message));
            Assert.That(cloudFiles.SyncRootInSyncPairs, Is.Empty);
            if (hasFinalizationFailure)
            {
                Assert.That(failure.Message, Does.Contain("Docs/report.txt"));
                Assert.That(VirtualFileUserFacingCopy.IsMetadataIncompleteMessage(failure.Message), Is.False);
                Assert.That(state!.PlaceholderIdentity, Is.Null);
            }
            else
            {
                Assert.That(failure, Is.SameAs(originalFailure));
                Assert.That(state!.PlaceholderIdentity, Is.Not.Empty);
            }
        }

        [Test]
        public async Task RunOnceAsync_PendingLocalFilesDoNotDelayFinalizationOfCompletedTransfers()
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher activityPublisher = new();
            LocalFilesPendingException pending = new(
                "Docs/locked.txt",
                SyncRunRequest.ForLocalChangedPaths(["Docs/locked.txt"]),
                "The file is being used by another process.");
            PublishingSyncPairWork inner = new(activityPublisher, "Docs/report.txt") { Failure = pending };
            FakeSyncStateStore stateStore = new();
            stateStore.UpsertFile(syncPair, "Docs/report.txt");
            RecordingCloudFilesAdapter cloudFiles = new();
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, activityPublisher, stateStore, cloudFiles);

            LocalFilesPendingException? failure = Assert.ThrowsAsync<LocalFilesPendingException>(
                () => work.RunOnceAsync(syncPair, SyncRunRequest.Full));

            SyncStateEntry? state = await stateStore.GetAsync(syncPair.Id.ToString("D"), "Docs/report.txt");
            Assert.Multiple(() =>
            {
                Assert.That(failure, Is.SameAs(pending));
                Assert.That(state!.PlaceholderIdentity, Is.Not.Empty);
                Assert.That(cloudFiles.SyncRootInSyncPairs, Is.Empty);
            });
        }

        [Test]
        public void RunOnceAsync_CancellationDoesNotFinalizeCompletedTransfers()
        {
            SyncPairSettings syncPair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            InMemoryAppActivityPublisher activityPublisher = new();
            OperationCanceledException cancellation = new();
            PublishingSyncPairWork inner = new(activityPublisher, "Docs/report.txt") { Failure = cancellation };
            RecordingCloudFilesAdapter cloudFiles = new();
            WindowsVirtualFilesUploadFinalizationPairWork work = new(inner, activityPublisher, new FakeSyncStateStore(), cloudFiles);

            Assert.That(Assert.ThrowsAsync<OperationCanceledException>(
                async () => await work.RunOnceAsync(syncPair, SyncRunRequest.Full)), Is.SameAs(cancellation));
            Assert.That(cloudFiles.InSyncPaths, Is.Empty);
            Assert.That(cloudFiles.SyncRootInSyncPairs, Is.Empty);
        }
    }
}
