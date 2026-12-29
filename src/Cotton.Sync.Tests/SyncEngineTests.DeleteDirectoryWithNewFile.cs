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
        public async Task RunOnceAsync_RemoteDirectoryDeletePreservesLocalNewChild()
        {
            const string directoryPath = "Archive";
            const string trackedPath = "Archive/tracked.bin";
            const string newPath = "Archive/new.txt";
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory(directoryPath);
            NodeFileManifestDto trackedRemote = RemoteFile(trackedPath, HashText("tracked"), sizeBytes: 7);
            LocalFileSnapshot newLocal = LocalFile(newPath, "new local");
            FakeLocalFileScanner scanner = new(newLocal)
            {
                Directories = { LocalDirectory(directoryPath) },
            };
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(stateStore, directoryPath, remoteDirectory.Node);
            await InsertPlaceholderBaselineAsync(stateStore, trackedPath, trackedRemote);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            SyncEngine engine = new(
                scanner,
                new FakeRemoteTreeCrawler(EmptyRemoteTree()),
                remoteFiles,
                stateStore,
                remoteDirectories: remoteDirectories);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [directoryPath, newPath],
                        [directoryPath, trackedPath]),
                });

            SyncStateEntry? directoryState = await stateStore.GetAsync("pair-a", directoryPath);

            Assert.Multiple(() =>
            {
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { newPath }));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.ActionRequiredMessage, Is.Null);
                Assert.That(directoryState, Is.Not.Null);
            });
        }
    }
}
