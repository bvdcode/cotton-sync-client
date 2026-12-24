// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDirectoryPlaceholderRepairPairWorkTests
    {
        [TestCase(true)]
        [TestCase(false)]
        [Platform(Include = "Win")]
        [Explicit("Registers a temporary Windows Cloud Files sync root.")]
        public async Task RepairAfterDirectoryReplacement_PreservesChildrenAndAvailability(bool inSync)
        {
            SyncPairSettings pair = CreateSyncPair(SyncPairMode.WindowsVirtualFiles);
            pair.Id = Guid.NewGuid();
            pair.LocalRootPath = Directory.CreateTempSubdirectory("cotton-directory-replacement-").FullName;
            const string source = "Source/Projects";
            const string target = "Destination/Projects";
            string sourcePath = Path.Combine(pair.LocalRootPath, source);
            string targetPath = Path.Combine(pair.LocalRootPath, target);
            Guid sourceId = Guid.NewGuid();
            Guid targetId = Guid.NewGuid();
            FakeSyncStateStore stateStore = new();
            stateStore.UpsertDirectory(pair, target, targetId);
            SyncStateEntry previous = new() { RelativePath = source, Kind = SyncEntryKind.Directory, RemoteNodeId = sourceId };
            WindowsCloudFilesNativeApi native = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(WindowsCloudFilesNativeApiIntegrationTests.GetShellHelperPath());
            WindowsCloudFilesAdapter adapter = new(nativeApi: native, storageProviderRegistrar: registrar);
            WindowsVirtualFilesDirectoryPlaceholderRepairPairWork repair = new(new RecordingSyncPairWork(), stateStore, adapter);
            try
            {
                using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(pair, new NoopWindowsCloudFilesCallbackHandler());
                Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                adapter.CreateDirectoryPlaceholder(WindowsCloudFilesDirectoryRequestFactory.Create(pair, previous, source));
                byte[] content = [1, 3, 5, 7];
                await File.WriteAllBytesAsync(Path.Combine(sourcePath, "local.bin"), content);
                Directory.Move(sourcePath, targetPath);
                native.SetPinState(targetPath, WindowsCloudFilesPinState.Pinned);
                native.SetInSyncState(targetPath, inSync);

                FakeSyncStateStore ambiguous = new();
                ambiguous.UpsertDirectory(pair, target, targetId);
                ambiguous.UpsertDirectory(pair, source, sourceId);
                byte[] before = native.GetPlaceholderIdentity(targetPath);
                WindowsVirtualFilesDirectoryPlaceholderRepairPairWork blocked = new(new RecordingSyncPairWork(), ambiguous, adapter);
                InvalidOperationException? failure = Assert.ThrowsAsync<InvalidOperationException>(() =>
                    blocked.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths([target])));
                Assert.That(failure!.Message, Is.EqualTo(VirtualFileUserFacingCopy.CreateFolderLocationUnconfirmedMessage(target)));
                Assert.That(native.GetPlaceholderIdentity(targetPath), Is.EqualTo(before));
                Assert.That(Directory.Exists(sourcePath), Is.False);
                Assert.That(await File.ReadAllBytesAsync(Path.Combine(targetPath, "local.bin")), Is.EqualTo(content));

                await repair.RunOnceAsync(pair, SyncRunRequest.ForLocalChangedPaths([target]));
                byte[] bytes = native.GetPlaceholderIdentity(targetPath);
                WindowsCloudFilesDirectoryPlaceholderIdentity identity = WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(bytes);
                Assert.Multiple(() =>
                {
                    Assert.That(identity.NodeId, Is.EqualTo(targetId));
                    Assert.That(identity.RelativePath, Is.EqualTo(target));
                    Assert.That(Directory.Exists(sourcePath), Is.False);
                    Assert.That(new WindowsCloudFilesPinStateResolver(File.GetAttributes).ReadExisting(targetPath),
                        Is.EqualTo(WindowsCloudFilesPinState.Pinned));
                    Assert.That(native.GetPlaceholderState(targetPath).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.EqualTo(inSync));
                });
                byte[] stale = (identity with { NodeId = sourceId, RelativePath = source }).ToBytes();
                Assert.Throws<IOException>(() => native.ReplaceDirectoryIdentity(targetPath, stale, stale));
                Assert.That(native.GetPlaceholderIdentity(targetPath), Is.EqualTo(bytes));
                await repair.RunOnceAsync(pair, SyncRunRequest.Full);
                Assert.That(await File.ReadAllBytesAsync(Path.Combine(targetPath, "local.bin")), Is.EqualTo(content));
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
