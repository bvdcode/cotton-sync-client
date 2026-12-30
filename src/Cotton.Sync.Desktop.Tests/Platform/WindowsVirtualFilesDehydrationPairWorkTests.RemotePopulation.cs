// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDehydrationPairWorkTests
    {
        [Test]
        public async Task RunOnceAsync_HydratesRemoteFileAddedDuringPinnedDirectoryPopulation()
        {
            SyncPairSettings syncPair = CreateVirtualFilesPair();
            FakeSyncStateStore stateStore = new();
            stateStore.UpsertEntry(CreateDirectoryState(syncPair, "Books"));
            stateStore.UpsertEntry(CreatePlaceholderState(syncPair, "Books/existing.epub"));
            FakeCloudFilesAdapter cloudFiles = new()
            {
                PlaceholderState = WindowsCloudFilesPlaceholderState.Placeholder
                    | WindowsCloudFilesPlaceholderState.Partial,
            };
            RecordingSyncPairWork inner = new()
            {
                OnRun = _ => stateStore.UpsertEntry(CreatePlaceholderState(syncPair, "Books/new.epub")),
            };
            Dictionary<string, int> fileReads = new(StringComparer.OrdinalIgnoreCase);
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(
                inner,
                stateStore,
                cloudFiles,
                new FakeContentHasher("remote-hash"),
                readDiskState: path =>
                {
                    if (path.EndsWith(Path.DirectorySeparatorChar + "Books", StringComparison.OrdinalIgnoreCase))
                    {
                        return CreatePinnedDirectoryDiskState();
                    }

                    fileReads.TryGetValue(path, out int readCount);
                    fileReads[path] = readCount + 1;
                    return readCount == 0
                        ? CreatePinnedRemoteOnlyDiskState()
                        : CreatePinnedHydratedDiskState();
                });

            await work.RunOnceAsync(
                syncPair,
                SyncRunRequest.ForLocalChangedPaths(["Books", "Books/existing.epub"]));

            Assert.Multiple(() =>
            {
                Assert.That(inner.Requests, Has.Count.EqualTo(1));
                Assert.That(inner.Requests[0].LocalChangedPaths, Is.EqualTo(new[] { "Books" }));
                Assert.That(
                    cloudFiles.HydratedPaths,
                    Is.EquivalentTo(new[] { "Books/existing.epub", "Books/new.epub" }));
                Assert.That(
                    stateStore.GetRequired(syncPair.Id, "Books/new.epub").PlaceholderHydrationState,
                    Is.EqualTo(SyncPlaceholderHydrationState.Hydrated));
            });
        }
    }
}
