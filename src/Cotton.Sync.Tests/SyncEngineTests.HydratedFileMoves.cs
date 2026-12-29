// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesMovesHydratedFileWhenLocalPathChangesWithoutContentChange()
        {
            const string oldPath = "Project/old-name.txt";
            const string newPath = "Project/new-name.txt";
            const string content = "same-content";
            WriteFile(newPath, content);
            LocalFileSnapshot local = LocalFile(newPath, content);
            NodeFileManifestDto oldRemote = RemoteFile(oldPath, local.ContentHash, sizeBytes: local.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(oldRemote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, oldPath, local.ContentHash, oldRemote, local.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? oldEntry = await stateStore.GetAsync("pair-a", oldPath);
            SyncStateEntry? newEntry = await stateStore.GetAsync("pair-a", newPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { newPath }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(oldEntry, Is.Null);
                Assert.That(newEntry?.RemoteFileId, Is.EqualTo(oldRemote.Id));
                Assert.That(newEntry?.PlaceholderHydrationState, Is.EqualTo(SyncPlaceholderHydrationState.None));
            });
        }
    }
}
