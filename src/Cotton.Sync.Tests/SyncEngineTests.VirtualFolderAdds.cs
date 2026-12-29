// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesAddsRemoteFileToExistingFolderWithoutHydrating()
        {
            const string directoryPath = "Projects";
            const string filePath = "Projects/new-file.txt";
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory(directoryPath);
            NodeFileManifestDto remoteFile = RemoteFile(filePath, HashText("server-content"), sizeBytes: 14);
            remoteFile.NodeId = remoteDirectory.Node.Id;
            RemoteTreeSnapshot remoteTree = RemoteTree(remoteFile);
            remoteTree.Directories.Add(remoteDirectory);
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(directoryPath));
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteFilePlaceholderWriter placeholderWriter = new();
            SyncEngine engine = CreateEngine(
                scanner,
                remoteTree,
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: placeholderWriter);
            await InsertDirectoryBaselineAsync(stateStore, directoryPath, remoteDirectory.Node);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", filePath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(placeholderWriter.Requests.Select(request => request.RelativePath), Is.EqualTo(new[] { filePath }));
                Assert.That(entry?.RemoteFileId, Is.EqualTo(remoteFile.Id));
                Assert.That(entry?.PlaceholderHydrationState, Is.EqualTo(SyncPlaceholderHydrationState.RemoteOnly));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }
    }
}
