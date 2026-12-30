// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(HttpStatusCode.Forbidden, SyncPairMaterializationMode.FullMirror)]
        [TestCase(HttpStatusCode.InsufficientStorage, SyncPairMaterializationMode.FullMirror)]
        [TestCase(HttpStatusCode.Forbidden, SyncPairMaterializationMode.WindowsVirtualFiles)]
        [TestCase(HttpStatusCode.InsufficientStorage, SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RestoresLocalRenameWhenRemoteMoveIsRejected(
            HttpStatusCode statusCode, SyncPairMaterializationMode materializationMode)
        {
            const string sourcePath = "shared/source.txt";
            const string targetPath = "own/renamed.txt";
            const string content = "same-content";
            WriteFile(targetPath, content);
            LocalFileSnapshot local = LocalFile(targetPath, content);
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText(content), sizeBytes: content.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.MoveFailureStatuses[remote.Id] = statusCode;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, sourcePath, remote.ContentHash, remote, local.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(materializationMode),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [sourcePath, targetPath],
                        [],
                        [new LocalPathRename(sourcePath, targetPath)]),
                });

            string sourceFullPath = Path.Combine(_root, sourcePath.Replace('/', Path.DirectorySeparatorChar));
            string targetFullPath = Path.Combine(_root, targetPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(sourceFullPath), Is.EqualTo(content));
                Assert.That(File.Exists(targetFullPath), Is.False);
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(result.DeferredLocalPaths, Is.EquivalentTo(new[] { sourcePath, targetPath }));
                Assert.That(result.Activities.Single().Kind, Is.EqualTo(SyncActivityKind.Skipped));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Not.Null);
            Assert.That(await stateStore.GetAsync("pair-a", targetPath), Is.Null);
        }

        [TestCase(HttpStatusCode.Forbidden, SyncPairMaterializationMode.FullMirror)]
        [TestCase(HttpStatusCode.InsufficientStorage, SyncPairMaterializationMode.FullMirror)]
        [TestCase(HttpStatusCode.Forbidden, SyncPairMaterializationMode.WindowsVirtualFiles)]
        [TestCase(HttpStatusCode.InsufficientStorage, SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RetriesLocalRenameAfterRemoteMoveRejection(
            HttpStatusCode statusCode, SyncPairMaterializationMode materializationMode)
        {
            const string sourcePath = "shared/source.txt";
            const string targetPath = "own/renamed.txt";
            const string content = "same-content";
            WriteFile(targetPath, content);
            LocalFileSnapshot local = LocalFile(targetPath, content);
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText(content), sizeBytes: content.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.MoveFailureStatuses[remote.Id] = statusCode;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, sourcePath, remote.ContentHash, remote, local.SizeBytes);
            SyncRunOptions options = new()
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [sourcePath, targetPath],
                    [],
                    [new LocalPathRename(sourcePath, targetPath)]),
            };

            SyncRunResult deferred = await engine.RunOnceAsync(Pair(materializationMode), options);
            remoteFiles.MoveFailureStatuses.Clear();

            SyncRunResult retried = await engine.RunOnceAsync(Pair(materializationMode), options);

            Assert.Multiple(() =>
            {
                Assert.That(deferred.DeferredLocalPaths, Is.EquivalentTo(new[] { sourcePath, targetPath }));
                Assert.That(retried.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Moves[0].RelativePath, Is.EqualTo(targetPath));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
            Assert.That((await stateStore.GetAsync("pair-a", targetPath))?.RemoteFileId, Is.EqualTo(remote.Id));
        }

        [TestCase(HttpStatusCode.Forbidden)]
        [TestCase(HttpStatusCode.InsufficientStorage)]
        public async Task RunOnceAsync_RetriesOnlineOnlyPlaceholderMoveAfterRemoteRejection(
            HttpStatusCode statusCode)
        {
            const string sourcePath = "shared/source.txt";
            const string targetPath = "shared/renamed.txt";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto remote = RemoteFile(
                sourcePath,
                HashText("remote-content"),
                remoteFileId,
                sizeBytes: 1024);
            LocalFileSnapshot targetPlaceholder = CloudFilesPlaceholderLocal(targetPath, remote.SizeBytes);
            targetPlaceholder.LastWriteUtc = remote.UpdatedAt;
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.MoveFailureStatuses[remote.Id] = statusCode;
            FakeRemoteFilePlaceholderWriter placeholderWriter = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                new FakeLocalFileScanner(targetPlaceholder),
                new PathOnlyRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore,
                remoteFilePlaceholderWriter: placeholderWriter);
            await InsertPlaceholderBaselineAsync(stateStore, sourcePath, remote);
            SyncRunOptions options = new()
            {
                Scope = SyncRunScope.ForLocalChangedPaths([sourcePath, targetPath]),
            };

            SyncRunResult deferred = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                options);
            remoteFiles.MoveFailureStatuses.Clear();

            SyncRunResult retried = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                options);

            Assert.Multiple(() =>
            {
                Assert.That(deferred.DeferredLocalPaths, Is.EquivalentTo(new[] { sourcePath, targetPath }));
                Assert.That(retried.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Moves[0].RelativePath, Is.EqualTo(targetPath));
                Assert.That(placeholderWriter.Requests, Has.Count.EqualTo(1));
                Assert.That(placeholderWriter.Requests[0].RelativePath, Is.EqualTo(targetPath));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
            Assert.That((await stateStore.GetAsync("pair-a", targetPath))?.RemoteFileId, Is.EqualTo(remote.Id));
        }
    }
}
