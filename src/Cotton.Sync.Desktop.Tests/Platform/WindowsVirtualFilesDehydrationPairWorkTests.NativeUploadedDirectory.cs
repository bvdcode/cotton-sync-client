// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Security.Cryptography;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDehydrationPairWorkTests
    {
        [TestCase(false)]
        [TestCase(true)]
        [Platform(Include = "Win")]
        [Explicit("Registers a temporary Windows Cloud Files sync root.")]
        public async Task RunOnceAsync_UnpinnedDirectoryCompletesWithoutChangingChildStatus_AfterUploadFinalization(
            bool pendingChild)
        {
            SyncPairSettings pair = CreateVirtualFilesPair();
            pair.Id = Guid.NewGuid();
            string root = Path.Combine(Path.GetTempPath(), "cotton-upload-status-" + pair.Id.ToString("N"));
            pair.LocalRootPath = root;
            SyncStateEntry directory = CreateDirectoryState(pair, "Reports");
            SyncStateEntry child = CreatePlaceholderState(pair, "Reports/report.txt");
            child.RemoteNodeId = directory.RemoteNodeId;
            string directoryPath = Path.Combine(root, directory.RelativePath);
            string childPath = Path.Combine(root, child.RelativePath);
            WindowsCloudFilesNativeApi nativeApi = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(WindowsCloudFilesNativeApiIntegrationTests.GetShellHelperPath());
            WindowsCloudFilesAdapter adapter = new(nativeApi: nativeApi, storageProviderRegistrar: registrar);
            Directory.CreateDirectory(root);
            try
            {
                using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(pair, new NoopWindowsCloudFilesCallbackHandler());
                adapter.CreateDirectoryPlaceholder(WindowsCloudFilesDirectoryRequestFactory.Create(pair, directory, directory.RelativePath));
                nativeApi.SetPinState(directoryPath, WindowsCloudFilesPinState.Unpinned);
                byte[] directoryIdentity = nativeApi.GetPlaceholderIdentity(directoryPath);
                byte[] content = "Quarterly report"u8.ToArray();
                await File.WriteAllBytesAsync(childPath, content);
                child.RemoteFileManifestId = Guid.NewGuid();
                child.RemoteContentHash = Convert.ToHexStringLower(SHA256.HashData(content));
                child.LocalContentHash = child.RemoteContentHash;
                child.RemoteSizeBytes = content.Length;
                child.LocalSizeBytes = content.Length;
                child.LocalLastWriteUtc = File.GetLastWriteTimeUtc(childPath);
                RemoteFilePlaceholderResult finalized = await adapter.FinalizeUploadedFilePlaceholderAsync(pair, child);
                child.PlaceholderIdentity = finalized.PlaceholderIdentity;
                child.PlaceholderHydrationState = finalized.HydrationState;
                child.LocalSizeBytes = finalized.LocalSizeBytes;
                child.LocalLastWriteUtc = finalized.LocalLastWriteUtc;
                nativeApi.SetPinState(childPath, WindowsCloudFilesPinState.Pinned);
                nativeApi.SetInSyncState(childPath, inSync: !pendingChild);
                nativeApi.SetInSyncState(directoryPath, inSync: false);
                Assert.That(nativeApi.GetPlaceholderState(directoryPath).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.False);
                Assert.That(nativeApi.GetPlaceholderState(childPath).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.EqualTo(!pendingChild));
                FakeSyncStateStore store = new();
                store.UpsertEntry(directory);
                store.UpsertEntry(child);
                RecordingSyncPairWork inner = new();
                WindowsVirtualFilesDirectoryPlaceholderRepairPairWork work = new(inner, store, adapter);
                SyncRunRequest request = SyncRunRequest.ForLocalChangedPaths([child.RelativePath]);

                await work.RunOnceAsync(pair, request);

                byte[] actual = await File.ReadAllBytesAsync(childPath);
                Assert.Multiple(() =>
                {
                    Assert.That(inner.Requests, Is.EqualTo(new[] { request }));
                    Assert.That(nativeApi.GetPlaceholderState(directoryPath).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.EqualTo(!pendingChild));
                    Assert.That(nativeApi.GetPlaceholderState(childPath).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.EqualTo(!pendingChild));
                    Assert.That(nativeApi.GetPlaceholderIdentity(directoryPath), Is.EqualTo(directoryIdentity));
                    Assert.That(nativeApi.GetPlaceholderIdentity(childPath), Is.EqualTo(finalized.PlaceholderIdentity));
                    Assert.That(File.GetAttributes(directoryPath).HasFlag((FileAttributes)FileAttributeUnpinned), Is.True);
                    Assert.That(File.GetAttributes(childPath).HasFlag((FileAttributes)FileAttributePinned), Is.True);
                    Assert.That(actual, Is.EqualTo(content));
                });
                if (!pendingChild)
                {
                    string shellState = await ReadStorageProviderStateAsync(directoryPath);
                    Assert.That(shellState, Is.Not.Empty.And.Not.EqualTo("4"));
                }
            }
            finally
            {
                nativeApi.UnregisterSyncRoot(root);
                registrar.Unregister(pair.Id, root);
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
