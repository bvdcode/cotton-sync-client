// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDehydrationPairWorkTests
    {
        [TestCase("Photos", 0x80070002u)]
        [TestCase(".", 0x80070003u)]
        [TestCase("Photos/Old/item.txt", 0x80070002u)]
        public async Task Pinning_SkipsDisappearedFileWithoutAuthorizingDeletesOrMarkingParentsComplete(string selection, uint error)
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            store.UpsertEntry(CreateDirectoryState(pair, "Photos"));
            store.UpsertEntry(CreateDirectoryState(pair, "Photos/Old"));
            store.UpsertEntry(CreateDirectoryState(pair, "Photos/Other"));
            const string gone = "Photos/Old/item.txt";
            const string next = "Photos/Other/next.txt";
            store.UpsertEntry(CreateDownloadedState(pair, gone));
            store.UpsertEntry(CreatePlaceholderState(pair, next));
            FakeCloudFilesAdapter adapter = new()
            {
                Inspecting = path =>
                {
                    if (path == gone)
                    {
                        throw new WindowsCloudFilesNativeException("CreateFile", unchecked((int)error));
                    }
                },
            };
            RecordingSyncPairWork inner = new();
            WindowsCloudFilesDiagnostics diagnostics = new();
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(inner, store, adapter,
                new FakeContentHasher("remote-hash"), diagnostics,
                path => Path.GetFileName(path) == "next.txt" && adapter.HydratedPaths.Count == 0
                    ? CreatePinnedRemoteOnlyDiskState() : ReadPinnedState(path));

            await work.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths([selection, "other.txt"]));

            SyncRunRequest followUp = inner.Requests.Single();
            Assert.Multiple(() =>
            {
                Assert.That(followUp.LocalChangedPaths, Is.EqualTo(new[] { "other.txt" }));
                Assert.That(followUp.LocalDeletedPaths, Is.Empty);
                Assert.That(adapter.RestoredPaths, Is.Empty);
                Assert.That(adapter.InSyncPaths, Does.Not.Contain("Photos"));
                Assert.That(adapter.InSyncPaths, Does.Not.Contain("Photos/Old"));
                Assert.That(diagnostics.Snapshot().Any(item => item.Status == "skipped"
                    && item.RelativePath == gone && item.HResult == unchecked((int)error)), Is.True);
                if (selection != gone)
                {
                    Assert.That(adapter.HydratedPaths, Is.EqualTo(new[] { next }));
                    Assert.That(adapter.InSyncPaths, Does.Contain("Photos/Other"));
                    Assert.That(store.GetRequired(pair.Id, next).PlaceholderHydrationState, Is.EqualTo(SyncPlaceholderHydrationState.Hydrated));
                }
            });
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public async Task Pinning_DoesNotRestoreRemovedFileFromAnOldSnapshot(bool deletion, bool rename)
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            const string path = "Photos/old.txt";
            store.UpsertEntry(CreateDirectoryState(pair, "Photos"));
            store.UpsertEntry(deletion || rename ? CreatePlaceholderState(pair, path) : CreateDownloadedState(pair, path));
            RecordingSyncPairWork inner = new();
            FakeCloudFilesAdapter adapter = new();
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(inner, store, adapter,
                readDiskState: file => Path.HasExtension(file) ? null : CreatePinnedDirectoryDiskState());
            SyncRunRequest request = SyncRunRequest.ForLocalChangedPaths(
                rename ? ["Photos", path, "Photos/new.txt"] : ["Photos", "other.txt"],
                deletion ? [path] : [],
                localRenames: rename ? [new LocalPathRename(path, "Photos/new.txt")] : []);

            await work.RunOnceAsync(pair, request);

            SyncRunRequest followUp = inner.Requests.Single();
            Assert.That(followUp.LocalChangedPaths, Is.EquivalentTo(request.LocalChangedPaths.Except(["Photos"])));
            Assert.That(followUp.LocalDeletedPaths, Is.EqualTo(request.LocalDeletedPaths));
            Assert.That(followUp.LocalRenames, Is.EqualTo(request.LocalRenames));
            Assert.That(adapter.RestoredPaths, Is.Empty);
            Assert.That(adapter.HydratedPaths, Is.Empty);
            Assert.That(adapter.InSyncPaths, Is.Empty);
        }

        [Test]
        [Platform(Include = "Win")]
        public async Task Pinning_RenameBetweenScanAndNativeMetadataReadPreservesTheMovedFile()
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("cotton-pinned-");
            try
            {
                SyncPairSettings pair = CreateVirtualFilesPair();
                pair.LocalRootPath = root.FullName;
                FakeSyncStateStore store = new();
                store.UpsertEntry(CreateDirectoryState(pair, "Photos"));
                store.UpsertEntry(CreateDownloadedState(pair, "Photos/clip.mp4"));
                string folder = root.CreateSubdirectory("Photos").FullName;
                string original = Path.Combine(folder, "clip.mp4");
                string moved = Path.Combine(folder, "moved.mp4");
                await File.WriteAllTextAsync(original, "file content");
                RecordingSyncPairWork inner = new();
                WindowsCloudFilesDiagnostics diagnostics = new();
                WindowsVirtualFilesDehydrationPairWork work = new(inner, store, new WindowsCloudFilesAdapter(),
                    new FakeCloudFilesAdapter(), diagnostics: diagnostics, readDiskState: path =>
                    {
                        if (path == original)
                        {
                            File.Move(original, moved);
                        }
                        return ReadPinnedState(path);
                    });

                await work.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths(["Photos", "other.txt"]));

                Assert.That(inner.Requests.Single().LocalChangedPaths, Is.EqualTo(new[] { "other.txt" }));
                Assert.That(File.Exists(original), Is.False);
                Assert.That(await File.ReadAllTextAsync(moved), Is.EqualTo("file content"));
                Assert.That(diagnostics.Snapshot().Any(item => item.Status == "skipped"
                    && item.RelativePath == "Photos/clip.mp4" && item.HResult == unchecked((int)0x80070002)), Is.True);
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Pinning_DisappearanceDuringDownloadLeavesParentsPending(bool afterTransfer)
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            store.UpsertEntry(CreateDirectoryState(pair, "Photos"));
            store.UpsertEntry(CreatePlaceholderState(pair, "Photos/item.txt"));
            RecordingSyncPairWork inner = new();
            FakeCloudFilesAdapter adapter = new();
            if (!afterTransfer)
            {
                adapter.Hydrating = _ => throw new WindowsCloudFilesNativeException("CreateFile", unchecked((int)0x80070002));
            }

            WindowsVirtualFilesDehydrationPairWork work = CreateWork(inner, store, adapter, readDiskState: path =>
            {
                if (!Path.HasExtension(path))
                {
                    return CreatePinnedDirectoryDiskState();
                }
                return adapter.HydratedPaths.Count == 0 ? CreatePinnedRemoteOnlyDiskState() : null;
            });
            await work.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths(["Photos"]));

            Assert.That(inner.Requests, Is.Empty);
            Assert.That(adapter.InSyncPaths, Is.Empty);
            Assert.That(store.GetRequired(pair.Id, "Photos/item.txt").PlaceholderHydrationState,
                Is.EqualTo(SyncPlaceholderHydrationState.RemoteOnly));
        }

        [Test]
        public async Task Pinning_MissingChildDirectoryDoesNotCompleteParentOrBlockSiblings()
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            store.UpsertEntry(CreateDirectoryState(pair, "Photos"));
            store.UpsertEntry(CreateDirectoryState(pair, "Photos/Old"));
            store.UpsertEntry(CreateDirectoryState(pair, "Photos/Other"));
            FakeCloudFilesAdapter adapter = new()
            {
                MarkingInSync = path =>
                {
                    if (path == "Photos/Old")
                    {
                        throw new WindowsCloudFilesNativeException("CreateFile", unchecked((int)0x80070003));
                    }
                },
            };
            RecordingSyncPairWork inner = new();
            WindowsCloudFilesDiagnostics diagnostics = new();
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(inner, store, adapter,
                diagnostics: diagnostics, readDiskState: ReadPinnedState);

            await work.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths(["Photos"]));

            Assert.That(adapter.InSyncPaths, Is.EqualTo(new[] { "Photos/Other" }));
            Assert.That(diagnostics.Snapshot().Last().Status, Is.EqualTo("pending"));
            Assert.That(inner.Requests, Is.Empty);
        }

        [Test]
        public void Pinning_DoesNotIgnoreAccessDenied()
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            store.UpsertEntry(CreateDirectoryState(pair, "Photos"));
            store.UpsertEntry(CreateDownloadedState(pair, "Photos/item.txt"));
            WindowsCloudFilesNativeException denied = new("CreateFile", unchecked((int)0x80070005));
            FakeCloudFilesAdapter adapter = new() { Inspecting = _ => throw denied };
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(new RecordingSyncPairWork(), store,
                adapter, readDiskState: ReadPinnedState);

            Assert.That(Assert.ThrowsAsync<WindowsCloudFilesNativeException>(
                () => work.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths(["Photos"]))), Is.SameAs(denied));
        }

        private static SyncStateEntry CreateDownloadedState(SyncPairSettings pair, string path)
        {
            SyncStateEntry entry = CreatePlaceholderState(pair, path);
            entry.PlaceholderHydrationState = SyncPlaceholderHydrationState.Hydrated;
            entry.LocalContentHash = entry.RemoteContentHash;
            entry.LocalSizeBytes = entry.RemoteSizeBytes;
            entry.LocalLastWriteUtc = CreatePinnedHydratedDiskState().LastWriteUtc;
            return entry;
        }
    }
}
