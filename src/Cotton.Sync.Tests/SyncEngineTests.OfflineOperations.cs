// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using System.Text;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_DefersRemoteMoveDuringTransientOfflineFailureAndRetriesLater(
            SyncPairMaterializationMode materializationMode)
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

            SyncRunResult deferred = await engine.RunOnceAsync(Pair(materializationMode), options);

            Assert.Multiple(() =>
            {
                Assert.That(deferred.DeferredLocalPaths, Is.EquivalentTo(new[] { sourcePath, targetPath }));
                Assert.That(remoteFiles.Moves, Is.Empty);
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Not.Null);

            remoteFiles.MoveFailureStatuses.Clear();
            SyncRunResult retried = await engine.RunOnceAsync(Pair(materializationMode), options);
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

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_DefersRemoteDeleteDuringTransientOfflineFailureAndRetriesLater(
            SyncPairMaterializationMode materializationMode)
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

            SyncRunResult deferred = await engine.RunOnceAsync(Pair(materializationMode));
            SyncStateEntry? deferredEntry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(deferred.DeferredLocalPaths, Is.EqualTo(new[] { relativePath }));
                Assert.That(remoteFiles.Deletes, Has.Count.EqualTo(1));
                Assert.That(deferredEntry, Is.Not.Null);
            });

            remoteFiles.DeleteFailureStatuses.Clear();
            SyncRunResult retried = await engine.RunOnceAsync(
                Pair(materializationMode),
                new SyncRunOptions { Scope = SyncRunScope.ForLocalChangedPaths(deferred.DeferredLocalPaths) });
            SyncStateEntry? retriedEntry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(retried.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.Deletes, Has.Count.EqualTo(2));
                Assert.That(retriedEntry, Is.Null);
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_DefersOfflineRenameAndDeleteTogetherAndRetriesBoth(
            SyncPairMaterializationMode materializationMode)
        {
            const string sourcePath = "offline/source.txt";
            const string targetPath = "offline/renamed.txt";
            const string deletedPath = "offline/deleted.txt";
            LocalFileSnapshot local = LocalFile(targetPath, "renamed-content");
            NodeFileManifestDto remoteSource = RemoteFile(sourcePath, HashText("renamed-content"));
            NodeFileManifestDto remoteDeleted = RemoteFile(deletedPath, HashText("deleted-content"));
            FakeRemoteFileSynchronizer remoteFiles = new FakeRemoteFileSynchronizer();
            remoteFiles.MoveFailureStatuses[remoteSource.Id] = HttpStatusCode.ServiceUnavailable;
            remoteFiles.DeleteFailureStatuses[remoteDeleted.Id] = HttpStatusCode.ServiceUnavailable;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remoteSource, remoteDeleted),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, sourcePath, remoteSource.ContentHash, remoteSource, localSizeBytes: local.SizeBytes);
            await InsertBaselineAsync(stateStore, deletedPath, remoteDeleted.ContentHash, remoteDeleted);
            SyncRunOptions options = new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [sourcePath, targetPath, deletedPath],
                    [deletedPath],
                    [new LocalPathRename(sourcePath, targetPath)]),
            };

            SyncRunResult deferred = await engine.RunOnceAsync(Pair(materializationMode), options);

            Assert.That(deferred.DeferredLocalPaths, Is.EquivalentTo(new[] { sourcePath, targetPath, deletedPath }));

            remoteFiles.MoveFailureStatuses.Clear();
            remoteFiles.DeleteFailureStatuses.Clear();
            SyncRunResult retried = await engine.RunOnceAsync(Pair(materializationMode), options);
            SyncStateEntry? sourceEntry = await stateStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? targetEntry = await stateStore.GetAsync("pair-a", targetPath);
            SyncStateEntry? deletedEntry = await stateStore.GetAsync("pair-a", deletedPath);

            Assert.Multiple(() =>
            {
                Assert.That(retried.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.Moves.Select(move => move.RelativePath).ToArray(), Is.EqualTo(new[] { targetPath }));
                Assert.That(remoteFiles.Deletes, Has.Count.EqualTo(2));
                Assert.That(remoteFiles.Deletes.Select(delete => delete.NodeFileId).ToArray(), Is.All.EqualTo(remoteDeleted.Id));
                Assert.That(sourceEntry, Is.Null);
                Assert.That(targetEntry?.RemoteFileId, Is.EqualTo(remoteSource.Id));
                Assert.That(deletedEntry, Is.Null);
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_DefersOfflineEditUntilRemoteUploadSucceeds(
            SyncPairMaterializationMode materializationMode)
        {
            const string relativePath = "offline/edited.txt";
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("old-content"));
            LocalFileSnapshot local = LocalFile(relativePath, "edited-while-offline");
            FakeRemoteFileSynchronizer remoteFiles = new FakeRemoteFileSynchronizer();
            remoteFiles.UploadFailureRelativePaths.Add(relativePath);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(
                stateStore,
                relativePath,
                remote.ContentHash,
                remote,
                localSizeBytes: Encoding.UTF8.GetByteCount("old-content"));

            SyncRunResult deferred = await engine.RunOnceAsync(Pair(materializationMode));

            Assert.Multiple(() =>
            {
                Assert.That(deferred.DeferredLocalPaths, Is.EqualTo(new[] { relativePath }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
            });

            remoteFiles.UploadFailureRelativePaths.Clear();
            SyncRunResult retried = await engine.RunOnceAsync(
                Pair(materializationMode),
                new SyncRunOptions { Scope = SyncRunScope.ForLocalChangedPaths(deferred.DeferredLocalPaths) });
            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(retried.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.Uploads, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Uploads[0].RelativePath, Is.EqualTo(relativePath));
                Assert.That(entry?.LocalContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(entry?.RemoteContentHash, Is.EqualTo(local.ContentHash));
            });
        }
    }
}
