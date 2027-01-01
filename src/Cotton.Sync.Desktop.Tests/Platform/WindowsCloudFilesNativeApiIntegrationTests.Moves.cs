// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.VirtualFiles;
using Microsoft.Win32;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesNativeApiIntegrationTests
    {
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        [Explicit("Registers a temporary Windows Cloud Files sync root.")]
        public void RefreshPlaceholders_AfterDirectoryMovePreservesOwnershipAndUpdatesPaths(
            bool clearInSync, bool changeTimestamp)
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-cloud-files-move-" + Guid.NewGuid().ToString("N"));
            Guid pairId = Guid.NewGuid();
            Guid rootId = Guid.NewGuid();
            DateTime timestamp = DateTime.UtcNow.AddMinutes(-1);
            WindowsCloudFilesNativeApi nativeApi = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(GetShellHelperPath());
            WindowsCloudFilesAdapter adapter = new(nativeApi: nativeApi, storageProviderRegistrar: registrar);
            Directory.CreateDirectory(root);
            RemoteDirectoryMaterializationRequest directoryRequest = new(
                pairId.ToString("D"), root, rootId, "Projects",
                new NodeDto { Id = Guid.NewGuid(), ParentId = rootId, Name = "Projects", CreatedAt = timestamp, UpdatedAt = timestamp });
            RemoteFilePlaceholderRequest fileRequest = new(
                pairId.ToString("D"), root, rootId, "Projects/report.txt",
                new NodeFileManifestDto
                {
                    Id = Guid.NewGuid(), NodeId = directoryRequest.RemoteDirectory.Id,
                    FileManifestId = Guid.NewGuid(), Name = "report.txt", SizeBytes = 12,
                    ContentHash = "remote-content", ETag = "remote-version", CreatedAt = timestamp, UpdatedAt = timestamp,
                });
            bool registeredBeforeConnecting = nativeApi.IsSyncRootRegistered(root);
            bool registeredAfterDisconnecting;
            try
            {
                using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(
                    new SyncPairSettings
                    {
                        Id = pairId, LocalRootPath = root, RemoteRootNodeId = rootId,
                        Mode = SyncPairMode.WindowsVirtualFiles, IsEnabled = true,
                    }, new NoopWindowsCloudFilesCallbackHandler());
                adapter.CreateDirectoryPlaceholder(directoryRequest);
                RemoteFilePlaceholderResult previous = adapter.CreateFilePlaceholder(fileRequest);
                Directory.CreateDirectory(Path.Combine(root, "Archive"));
                Directory.Move(Path.Combine(root, "Projects"), Path.Combine(root, "Archive", "Projects"));
                string movedDirectory = Path.Combine(root, "Archive", "Projects");
                string movedFile = Path.Combine(movedDirectory, "report.txt");
                nativeApi.SetInSyncState(movedDirectory);

                DesktopCloudFilesPlaceholderWriter writer = new(cloudFilesAdapter: adapter);
                SyncPair pair = new() { SyncPairId = pairId.ToString("D"), RemoteRootNodeId = rootId, LocalRootPath = root };
                Assert.That(writer.ReadDirectoryId(pair, "Archive/Projects"), Is.EqualTo(directoryRequest.RemoteDirectory.Id));
                adapter.CreateDirectoryPlaceholder(directoryRequest with { RelativePath = "Archive/Projects" });
                RemoteFilePlaceholderRequest movedRequest = fileRequest with { RelativePath = "Archive/Projects/report.txt" };
                Assert.That(writer.ReadFileId(pair, movedRequest.RelativePath), Is.EqualTo(fileRequest.RemoteFile.Id));
                pair.RemoteRootNodeId = Guid.NewGuid();
                Assert.That(writer.ReadDirectoryId(pair, "Archive/Projects"), Is.Null);
                Assert.That(writer.ReadFileId(pair, movedRequest.RelativePath), Is.Null);
                DateTime editedAt = timestamp.AddHours(1);
                if (changeTimestamp)
                {
                    File.SetLastWriteTimeUtc(movedFile, editedAt);
                }
                if (clearInSync)
                {
                    nativeApi.SetInSyncState(movedFile, inSync: false);
                    Assert.That(nativeApi.GetPlaceholderState(movedFile).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.False);
                }
                if (changeTimestamp)
                {
                    WindowsCloudFilesNativeException? failure = Assert.Throws<WindowsCloudFilesNativeException>(
                        () => adapter.CreateFilePlaceholder(movedRequest));
                    Assert.Multiple(() =>
                    {
                        Assert.That(failure!.HResult, Is.EqualTo(unchecked((int)0x80070179)));
                        Assert.That(File.GetLastWriteTimeUtc(movedFile), Is.EqualTo(editedAt));
                        Assert.That(nativeApi.GetPlaceholderIdentity(movedFile), Is.EqualTo(previous.PlaceholderIdentity));
                        Assert.That(nativeApi.GetPlaceholderState(movedFile).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.False);
                    });
                    return;
                }

                adapter.CreateFilePlaceholder(movedRequest);

                WindowsCloudFilesDirectoryPlaceholderIdentity directoryIdentity =
                    WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(nativeApi.GetPlaceholderIdentity(movedDirectory));
                WindowsCloudFilesPlaceholderIdentity fileIdentity =
                    WindowsCloudFilesPlaceholderIdentity.Parse(nativeApi.GetPlaceholderIdentity(movedFile));
                Assert.Multiple(() =>
                {
                    Assert.That(directoryIdentity.RelativePath, Is.EqualTo("Archive/Projects"));
                    Assert.That(directoryIdentity.NodeId, Is.EqualTo(directoryRequest.RemoteDirectory.Id));
                    Assert.That(fileIdentity.RelativePath, Is.EqualTo("Archive/Projects/report.txt"));
                    Assert.That(fileIdentity.NodeFileId, Is.EqualTo(fileRequest.RemoteFile.Id));
                    Assert.That(fileIdentity.SyncPairId, Is.EqualTo(pairId));
                    Assert.That(new FileInfo(movedFile).Length, Is.EqualTo(12));
                    Assert.That(File.GetAttributes(movedFile).HasFlag(FileAttributes.Offline), Is.True);
                    Assert.That(nativeApi.GetPlaceholderState(movedFile).HasFlag(WindowsCloudFilesPlaceholderState.InSync), Is.True);
                    Assert.That(Directory.Exists(Path.Combine(root, "Projects")), Is.False);
                });
            }
            finally
            {
                registeredAfterDisconnecting = nativeApi.IsSyncRootRegistered(root);
                nativeApi.UnregisterSyncRoot(root);
                registrar.Unregister(pairId, root);
                Directory.Delete(root, recursive: true);
            }

            Assert.Multiple(() =>
            {
                Assert.That(registeredBeforeConnecting, Is.False);
                Assert.That(registeredAfterDisconnecting, Is.True);
                Assert.That(HasShellRegistration(pairId), Is.False);
            });
        }

        private static bool HasShellRegistration(Guid syncPairId)
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }

            using RegistryKey? syncRoots = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            return syncRoots is not null
                && syncRoots.GetSubKeyNames().Any(name => name.EndsWith(syncPairId.ToString("N"), StringComparison.OrdinalIgnoreCase));
        }
    }
}
