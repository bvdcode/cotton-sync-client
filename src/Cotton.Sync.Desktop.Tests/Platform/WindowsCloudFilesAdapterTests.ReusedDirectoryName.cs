// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesAdapterTests
    {
        [TestCase(true, -1, false)]
        [TestCase(false, -1, true)]
        [TestCase(true, 18, false)]
        [TestCase(false, 18, true)]
        public async Task FinalizeTrackedDirectory_NewFolderTakesTheNameOfMovedFolder(
            bool movedInsideRoot, int syncedHoursFromNow, bool completed)
        {
            const string path = "New folder";
            const string movedPath = "Archive/Books";
            string root = Path.Combine(_tempDirectory, "root");
            string recreated = Directory.CreateDirectory(Path.Combine(root, path)).FullName;
            string moved = Path.GetFullPath(Path.Combine(root, movedPath));
            RemoteDirectoryMaterializationRequest request = CreateDirectoryRequest(root, path);
            FakeCloudFilesNativeApi native = new();
            if (movedInsideRoot)
            {
                Directory.CreateDirectory(moved);
                native.PlaceholderIdentities[moved] = WindowsCloudFilesDirectoryPlaceholderIdentity.Create(request, path).ToBytes();
            }
            SqliteSyncStateStore store = new(Path.Combine(_tempDirectory, "state.db"));
            await store.InitializeAsync();
            await store.UpsertAsync(new SyncStateEntry
            {
                SyncPairId = request.SyncPairId,
                Kind = SyncEntryKind.Directory,
                RelativePath = path,
                RemoteNodeId = request.RemoteDirectory.Id,
                SyncedAtUtc = DateTime.UtcNow.AddHours(syncedHoursFromNow),
            });
            WindowsCloudFilesAdapter adapter = new(CreatePolicy(), native,
                isReparsePoint: candidate => candidate == moved,
                isCloudFilesReparsePoint: candidate => candidate == moved);

            bool result = await adapter.FinalizeTrackedDirectoryAsync(request, store, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.EqualTo(completed));
                Assert.That(native.InSyncPaths, completed ? Does.Contain(recreated) : Is.Empty);
                Assert.That(native.UpdatedPlaceholders, completed ? Is.Not.Empty : Is.Empty);
            });
        }
    }
}
