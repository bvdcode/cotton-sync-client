// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDirectoryPlaceholderRepairPairWorkTests
    {
        [TestCase(true)]
        [TestCase(false)]
        [Platform(Include = "Win")]
        [Explicit("Registers a temporary Windows Cloud Files sync root.")]
        public async Task RepairAfterLocalDirectoryDeletion_PreservesRemoval(bool fullRun)
        {
            SyncPairSettings pair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            pair.Id = Guid.NewGuid();
            pair.LocalRootPath = Directory.CreateTempSubdirectory("cotton-directory-repair-").FullName;
            const string path = "Lessons";
            string localPath = Path.Combine(pair.LocalRootPath, path);
            FakeSyncStateStore stateStore = new();
            stateStore.UpsertDirectory(pair, path, Guid.NewGuid());
            SyncStateEntry state = (await stateStore.GetAsync(pair.Id.ToString("D"), path))!;
            WindowsCloudFilesNativeApi native = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(WindowsCloudFilesNativeApiIntegrationTests.GetShellHelperPath());
            WindowsCloudFilesAdapter adapter = new(nativeApi: native, storageProviderRegistrar: registrar);
            WindowsVirtualFilesDirectoryPlaceholderRepairPairWork repair = new(new RecordingSyncPairWork(), stateStore, adapter);
            try
            {
                using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(pair, new NoopWindowsCloudFilesCallbackHandler());
                adapter.CreateDirectoryPlaceholder(WindowsCloudFilesDirectoryRequestFactory.Create(pair, state, path));
                Assert.That(Directory.Exists(localPath), Is.True);
                Directory.Delete(localPath);
                stateStore.UpsertDirectory(pair, path + "/Module", Guid.NewGuid());
                SyncRunRequest request = fullRun ? SyncRunRequest.Full : SyncRunRequest.ForLocalChangedPaths([path]);
                string sibling = Path.Combine(pair.LocalRootPath, "Existing");
                Directory.CreateDirectory(sibling);
                stateStore.UpsertDirectory(pair, "Existing", Guid.NewGuid());
                await repair.RunOnceAsync(pair, request);
                await repair.RunOnceAsync(pair, request);
                if (fullRun)
                {
                    Assert.That(native.GetPlaceholderState(sibling).HasFlag(WindowsCloudFilesPlaceholderState.Placeholder), Is.True);
                }
                Assert.That(Directory.Exists(localPath), Is.False);
            }
            finally
            {
                native.UnregisterSyncRoot(pair.LocalRootPath);
                registrar.Unregister(pair.Id, pair.LocalRootPath);
                Directory.Delete(pair.LocalRootPath, recursive: true);
            }
        }
    }
}
