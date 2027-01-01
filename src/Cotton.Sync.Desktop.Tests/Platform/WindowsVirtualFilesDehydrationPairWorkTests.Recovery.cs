// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDehydrationPairWorkTests
    {
        [Test]
        public async Task RunOnceAsync_PeriodicRecoveryHydratesPersistedPinnedOfflineFilesOnce()
        {
            SyncPairSettings syncPair = CreateVirtualFilesPair();
            FakeSyncStateStore stateStore = new FakeSyncStateStore();
            stateStore.UpsertEntry(CreateDirectoryState(syncPair, "Music"));
            stateStore.UpsertEntry(CreatePlaceholderState(syncPair, "Music/pinned.mp3"));
            stateStore.UpsertEntry(CreatePlaceholderState(syncPair, "Music/online-only.mp3"));
            FakeCloudFilesAdapter cloudFiles = new FakeCloudFilesAdapter();
            RecordingSyncPairWork inner = new RecordingSyncPairWork();
            Dictionary<string, int> diskReads = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                inner,
                stateStore,
                cloudFiles,
                new FakeContentHasher("remote-hash"),
                readDiskState: path =>
                {
                    if (path.EndsWith("online-only.mp3", StringComparison.OrdinalIgnoreCase))
                    {
                        return CreateUnpinnedRemoteOnlyDiskState();
                    }

                    diskReads.TryGetValue(path, out int readCount);
                    diskReads[path] = readCount + 1;
                    return readCount == 0
                        ? CreatePinnedRemoteOnlyDiskState()
                        : CreatePinnedHydratedDiskState();
                });
            SyncRunRequest recoveryRequest = SyncRunRequest.ForFull(SyncRunCause.Periodic);

            await work.RunOnceAsync(syncPair, recoveryRequest);
            await work.RunOnceAsync(syncPair, recoveryRequest);

            Assert.Multiple(() =>
            {
                Assert.That(cloudFiles.HydratedPaths, Is.EqualTo(new[] { "Music/pinned.mp3" }));
                Assert.That(cloudFiles.HydratedPaths, Does.Not.Contain("Music/online-only.mp3"));
                Assert.That(cloudFiles.InSyncPaths, Is.EqualTo(new[] { "Music" }));
                Assert.That(inner.Requests, Has.Count.EqualTo(2));
                Assert.That(inner.Requests, Has.All.Matches<SyncRunRequest>(request => request.IsFull));
                Assert.That(stateStore.UpsertManyCallCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task RunOnceAsync_RecoveryOpensOnlyPinnedAndDownloadedFiles()
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            store.UpsertEntry(CreatePlaceholderState(pair, "pinned.mp3"));
            store.UpsertEntry(CreatePlaceholderState(pair, "online-only.mp3"));
            SyncStateEntry downloaded = CreatePlaceholderState(pair, "downloaded.mp3");
            downloaded.PlaceholderHydrationState = SyncPlaceholderHydrationState.Hydrated;
            store.UpsertEntry(downloaded);
            FakeCloudFilesAdapter cloudFiles = new();
            List<string> opened = [];
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                new RecordingSyncPairWork(), store, cloudFiles, new FakeContentHasher("remote-hash"),
                readDiskState: path =>
                {
                    opened.Add(Path.GetFileName(path));
                    return cloudFiles.HydratedPaths.Contains(Path.GetFileName(path))
                        ? CreatePinnedHydratedDiskState()
                        : CreatePinnedRemoteOnlyDiskState();
                },
                mayBePinned: static path => path.EndsWith("pinned.mp3", StringComparison.Ordinal));

            await work.RunOnceAsync(pair, SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.Multiple(() =>
            {
                Assert.That(opened, Does.Contain("pinned.mp3").And.Contain("downloaded.mp3"));
                Assert.That(opened, Does.Not.Contain("online-only.mp3"));
                Assert.That(cloudFiles.HydratedPaths, Does.Contain("pinned.mp3"));
            });
        }

        [Test]
        public async Task RunOnceAsync_NewLocalFilesGoStraightToSyncWithoutStateLookups()
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            RecordingSyncPairWork inner = new();
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                inner, store, new FakeCloudFilesAdapter(), new FakeContentHasher("remote-hash"),
                readDiskState: static _ => new WindowsVirtualFileDiskState(FileAttributes.Archive, 12, DateTime.UtcNow));

            await work.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths(["one.txt", "two.txt"]));

            Assert.Multiple(() =>
            {
                Assert.That(inner.Requests.Single().LocalChangedPaths, Is.EquivalentTo(new[] { "one.txt", "two.txt" }));
                Assert.That(store.GetCalls, Is.Zero);
            });
        }

        [Test]
        public async Task RunOnceAsync_RecoveryCreatesCloudIdentityForRegularParentOfHydratedFile()
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            SyncStateEntry directory = CreateDirectoryState(pair, "Lessons");
            store.UpsertEntry(directory);
            SyncStateEntry file = CreatePlaceholderState(pair, "Lessons/video.mp4");
            file.PlaceholderHydrationState = SyncPlaceholderHydrationState.Hydrated;
            store.UpsertEntry(file);
            FakeCloudFilesAdapter cloudFiles = new() { PlaceholderState = WindowsCloudFilesPlaceholderState.None };
            RecordingSyncPairWork inner = new();
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                inner, store, cloudFiles, new FakeContentHasher("remote-hash"),
                readDiskState: _ => CreatePinnedHydratedDiskState());

            await work.RunOnceAsync(pair, SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.Multiple(() =>
            {
                Assert.That(cloudFiles.CreatedDirectories, Has.Count.EqualTo(1));
                Assert.That(cloudFiles.CreatedDirectories[0].RelativePath, Is.EqualTo("Lessons"));
                Assert.That(cloudFiles.CreatedDirectories[0].RemoteDirectory.Id, Is.EqualTo(directory.RemoteNodeId));
                Assert.That(cloudFiles.InSyncPaths, Is.EqualTo(new[] { "Lessons" }));
                Assert.That(inner.Requests, Has.Count.EqualTo(1));
                Assert.That(cloudFiles.HydratedPaths, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_StalePinnedRecoveryYieldsToPrimarySync()
        {
            SyncPairSettings syncPair = CreateVirtualFilesPair();
            FakeSyncStateStore stateStore = new();
            stateStore.UpsertEntry(CreatePlaceholderState(syncPair, "Music/stale.mp3"));
            FakeCloudFilesAdapter cloudFiles = new();
            RecordingSyncPairWork inner = new();
            WindowsCloudFilesDiagnostics diagnostics = new();
            int diskReads = 0;
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                inner,
                stateStore,
                cloudFiles,
                new FakeContentHasher("stale-local-hash"),
                diagnostics,
                _ => diskReads++ == 0
                    ? CreatePinnedRemoteOnlyDiskState()
                    : CreatePinnedHydratedDiskState());
            SyncRunRequest request = SyncRunRequest.ForFull(SyncRunCause.Periodic);

            await work.RunOnceAsync(syncPair, request);

            Assert.Multiple(() =>
            {
                Assert.That(inner.Requests, Has.Count.EqualTo(1));
                Assert.That(inner.Requests[0].IsFull, Is.True);
                Assert.That(inner.Requests[0].Causes, Is.EqualTo(request.Causes));
                Assert.That(
                    diagnostics.Snapshot().Any(item =>
                        item.Operation == "manual-always-keep-recovery"
                        && item.Status == "skipped"
                        && item.RelativePath == "Music/stale.mp3"),
                    Is.True);
            });
        }

        [Test]
        public async Task RunOnceAsync_PeriodicRecoveryRunsOnceForEachVirtualFilesPair()
        {
            SyncPairSettings firstPair = CreateVirtualFilesPair();
            SyncPairSettings secondPair = CreateVirtualFilesPair();
            secondPair.Id = Guid.Parse("55555555-5555-5555-5555-555555555555");
            secondPair.LocalRootPath = Path.Combine(Path.GetTempPath(), "cotton-vfs-second-root");
            FakeSyncStateStore stateStore = new FakeSyncStateStore();
            stateStore.UpsertEntry(CreatePlaceholderState(firstPair, "pinned.txt"));
            stateStore.UpsertEntry(CreatePlaceholderState(secondPair, "pinned.txt"));
            FakeCloudFilesAdapter cloudFiles = new FakeCloudFilesAdapter();
            Dictionary<string, int> diskReads = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                new RecordingSyncPairWork(),
                stateStore,
                cloudFiles,
                new FakeContentHasher("remote-hash"),
                readDiskState: path =>
                {
                    diskReads.TryGetValue(path, out int readCount);
                    diskReads[path] = readCount + 1;
                    return readCount == 0
                        ? CreatePinnedRemoteOnlyDiskState()
                        : CreatePinnedHydratedDiskState();
                });
            SyncRunRequest recoveryRequest = SyncRunRequest.ForFull(SyncRunCause.Periodic);

            await work.RunOnceAsync(firstPair, recoveryRequest);
            await work.RunOnceAsync(secondPair, recoveryRequest);

            Assert.That(cloudFiles.HydratedPaths, Is.EqualTo(new[] { "pinned.txt", "pinned.txt" }));
        }
    }
}
