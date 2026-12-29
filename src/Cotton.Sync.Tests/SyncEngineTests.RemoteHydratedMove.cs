// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesFollowsRemoteMoveOfHydratedFileWithoutTransfer()
        {
            const string sourcePath = "Inbox/hydrated.txt";
            const string targetPath = "Archive/hydrated.txt";
            const string content = "hydrated content";
            Guid remoteFileId = Guid.NewGuid();
            WriteFile(sourcePath, content);
            LocalFileSnapshot local = LocalFile(sourcePath, content);
            NodeFileManifestDto baselineRemote = RemoteFile(
                sourcePath, local.ContentHash, remoteFileId, local.SizeBytes);
            NodeFileManifestDto movedRemote = RemoteFile(
                targetPath, local.ContentHash, remoteFileId, local.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(movedRemote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(
                stateStore, sourcePath, baselineRemote.ContentHash, baselineRemote, baselineRemote.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? sourceState = await stateStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? targetState = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(_root, sourcePath)), Is.False);
                Assert.That(File.ReadAllText(Path.Combine(_root, targetPath)), Is.EqualTo(content));
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(sourceState, Is.Null);
                Assert.That(targetState?.RemoteFileId, Is.EqualTo(remoteFileId));
                Assert.That(targetState?.PlaceholderHydrationState, Is.EqualTo(SyncPlaceholderHydrationState.None));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }
    }
}
