// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_DefersRemoteMoveDuringTransientOfflineFailureAndRetriesLater()
        {
            const string sourcePath = "offline/source.txt";
            const string targetPath = "offline/renamed.txt";
            LocalFileSnapshot local = LocalFile(targetPath, "local-content");
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText("local-content"));
            FakeRemoteFileSynchronizer remoteFiles = new FakeRemoteFileSynchronizer();
            remoteFiles.MoveFailureStatuses[remote.Id] = HttpStatusCode.ServiceUnavailable;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, sourcePath, remote.ContentHash, remote, localSizeBytes: local.SizeBytes);
            SyncRunOptions options = new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [sourcePath, targetPath],
                    [],
                    [new LocalPathRename(sourcePath, targetPath)]),
            };

            SyncRunResult deferred = await engine.RunOnceAsync(Pair(), options);

            Assert.Multiple(() =>
            {
                Assert.That(deferred.DeferredLocalPaths, Is.EquivalentTo(new[] { sourcePath, targetPath }));
                Assert.That(remoteFiles.Moves, Is.Empty);
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Not.Null);

            remoteFiles.MoveFailureStatuses.Clear();
            SyncRunResult retried = await engine.RunOnceAsync(Pair(), options);
            SyncStateEntry? sourceEntry = await stateStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? targetEntry = await stateStore.GetAsync("pair-a", targetPath);

            Assert.Multiple(() =>
            {
                Assert.That(retried.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Moves[0].RelativePath, Is.EqualTo(targetPath));
                Assert.That(sourceEntry, Is.Null);
                Assert.That(targetEntry?.RemoteFileId, Is.EqualTo(remote.Id));
            });
        }

        [Test]
        public async Task RunOnceAsync_DefersRemoteDeleteDuringTransientOfflineFailureAndRetriesLater()
        {
            const string relativePath = "offline/delete.txt";
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote-content"));
            FakeRemoteFileSynchronizer remoteFiles = new FakeRemoteFileSynchronizer();
            remoteFiles.DeleteFailureStatuses[remote.Id] = HttpStatusCode.ServiceUnavailable;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, relativePath, remote.ContentHash, remote);

            SyncRunResult deferred = await engine.RunOnceAsync(Pair());
            SyncStateEntry? deferredEntry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(deferred.DeferredLocalPaths, Is.EqualTo(new[] { relativePath }));
                Assert.That(remoteFiles.Deletes, Has.Count.EqualTo(1));
                Assert.That(deferredEntry, Is.Not.Null);
            });

            remoteFiles.DeleteFailureStatuses.Clear();
            SyncRunResult retried = await engine.RunOnceAsync(
                Pair(),
                new SyncRunOptions { Scope = SyncRunScope.ForLocalChangedPaths(deferred.DeferredLocalPaths) });
            SyncStateEntry? retriedEntry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(retried.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.Deletes, Has.Count.EqualTo(2));
                Assert.That(retriedEntry, Is.Null);
            });
        }
    }
}
