// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_SingleLocalRenameDoesNotTripRemoteMassDeleteGuard()
        {
            const string oldPath = "Library/old-name.txt";
            const string newPath = "Library/new-name.txt";
            const string content = "renamed-content";
            WriteFile(newPath, content);
            LocalFileSnapshot local = LocalFile(newPath, content);
            NodeFileManifestDto remote = RemoteFile(oldPath, local.ContentHash, sizeBytes: local.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, oldPath, local.ContentHash, remote, local.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair(), new SyncRunOptions
            {
                MaximumRemoteDeletesPerRun = 0,
            });

            SyncStateEntry? oldEntry = await stateStore.GetAsync("pair-a", oldPath);
            SyncStateEntry? newEntry = await stateStore.GetAsync("pair-a", newPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { newPath }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.Activities.Select(activity => activity.Kind),
                    Is.EqualTo(new[] { SyncActivityKind.Moved }));
                Assert.That(oldEntry, Is.Null);
                Assert.That(newEntry, Is.Not.Null);
                Assert.That(newEntry!.RemoteFileId, Is.EqualTo(remote.Id));
            });
        }
    }
}
