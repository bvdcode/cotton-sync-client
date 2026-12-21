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
        [TestCase(false, 0x80070002u)]
        [TestCase(false, 0x80070003u)]
        [TestCase(true, 0x80070002u)]
        public async Task RunOnceAsync_MissingDirectoryDuringRecoveryLeavesParentsPendingAndContinuesSync(
            bool duringWrite, uint error)
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            store.UpsertEntry(CreateDirectoryState(pair, "Photos"));
            AddPinnedFolder(pair, store, "Photos/Gone");
            AddPinnedFolder(pair, store, "Photos/Ready");
            void CheckPath(string? path)
            {
                if (path == "Photos/Gone")
                {
                    throw new WindowsCloudFilesNativeException("CreateFile", unchecked((int)error));
                }
            }

            FakeCloudFilesAdapter adapter = new()
            {
                Inspecting = duringWrite ? null : CheckPath,
                MarkingInSync = duringWrite ? CheckPath : null,
            };
            RecordingSyncPairWork inner = new();
            WindowsCloudFilesDiagnostics diagnostics = new();
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(inner, store, adapter,
                diagnostics: diagnostics, readDiskState: ReadPinnedState);
            SyncRunRequest request = SyncRunRequest.ForFull(SyncRunCause.Periodic);

            await work.RunOnceAsync(pair, request);

            Assert.Multiple(() =>
            {
                Assert.That(inner.Requests, Has.Count.EqualTo(1));
                Assert.That(inner.Requests[0].IsFull, Is.True);
                Assert.That(adapter.CreatedDirectories, Is.Empty);
                Assert.That(adapter.InSyncPaths, Is.EqualTo(new[] { "Photos/Ready" }));
                Assert.That(diagnostics.Snapshot().Any(item => item.Operation == "manual-always-keep-recovery"
                    && item.Status == "skipped" && item.RelativePath == "Photos/Gone"
                    && item.HResult == unchecked((int)error)), Is.True);
            });
        }

        [Test]
        public void RunOnceAsync_AccessDeniedDuringDirectoryRecoveryIsNotAMissingPath()
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            FakeSyncStateStore store = new();
            AddPinnedFolder(pair, store, "Photos");
            WindowsCloudFilesNativeException denied = new("CreateFile", unchecked((int)0x80070005));
            FakeCloudFilesAdapter adapter = new() { Inspecting = _ => throw denied };
            WindowsVirtualFilesDehydrationPairWork work = CreateWork(new RecordingSyncPairWork(), store,
                adapter, readDiskState: ReadPinnedState);

            Assert.That(Assert.ThrowsAsync<WindowsCloudFilesNativeException>(
                () => work.RunOnceAsync(pair, SyncRunRequest.ForFull(SyncRunCause.Periodic))), Is.SameAs(denied));
        }

        [Test]
        [Platform(Include = "Win")]
        public async Task RunOnceAsync_RenameAfterPinnedFileScanYieldsToSyncOnWindows()
        {
            DirectoryInfo root = Directory.CreateTempSubdirectory("cotton-recovery-");
            try
            {
                SyncPairSettings pair = CreateVirtualFilesPair();
                pair.LocalRootPath = root.FullName;
                FakeSyncStateStore store = new();
                AddPinnedFolder(pair, store, "Photos");
                string original = root.CreateSubdirectory("Photos").FullName;
                string renamed = Path.Combine(root.FullName, "Archive");
                await File.WriteAllTextAsync(Path.Combine(original, "item.txt"), "local edit");
                RecordingSyncPairWork inner = new();
                WindowsCloudFilesDiagnostics diagnostics = new();
                WindowsVirtualFilesDehydrationPairWork work = new(inner, store, new WindowsCloudFilesAdapter(),
                    new FakeCloudFilesAdapter(), diagnostics: diagnostics, readDiskState: path =>
                    {
                        if (Path.GetFileName(path) == "item.txt")
                        {
                            Directory.Move(original, renamed);
                        }
                        return ReadPinnedState(path);
                    });

                await work.RunOnceAsync(pair, SyncRunRequest.ForFull(SyncRunCause.Periodic));

                Assert.That(inner.Requests, Has.Count.EqualTo(1));
                Assert.That(Directory.Exists(original), Is.False);
                Assert.That(await File.ReadAllTextAsync(Path.Combine(renamed, "item.txt")), Is.EqualTo("local edit"));
                Assert.That(diagnostics.Snapshot().Any(item => item.Status == "skipped"
                    && item.RelativePath == "Photos" && item.HResult == unchecked((int)0x80070002)), Is.True);
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        private static void AddPinnedFolder(SyncPairSettings pair, FakeSyncStateStore store, string path)
        {
            store.UpsertEntry(CreateDirectoryState(pair, path));
            SyncStateEntry file = CreatePlaceholderState(pair, path + "/item.txt");
            file.PlaceholderHydrationState = SyncPlaceholderHydrationState.Hydrated;
            store.UpsertEntry(file);
        }

        private static WindowsVirtualFileDiskState ReadPinnedState(string path)
        {
            return Path.HasExtension(path) ? CreatePinnedHydratedDiskState() : CreatePinnedDirectoryDiskState();
        }
    }
}
