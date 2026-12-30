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
        [TestCase(SyncPairMaterializationMode.FullMirror, false)]
        [TestCase(SyncPairMaterializationMode.FullMirror, true)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, false)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, true)]
        public async Task RunOnceAsync_UploadsLocalEditAfterConflict(SyncPairMaterializationMode mode, bool storedAsUnresolved)
        {
            const string relativePath = "report.txt";
            (FakeRemoteFileSynchronizer remoteFiles, NodeFileManifestDto remote) = CreateConflict(relativePath);
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(
                stateStore,
                relativePath,
                HashText(storedAsUnresolved ? "local edit" : "original"),
                storedAsUnresolved ? remote : RemoteFile(relativePath, HashText("original"), remote.Id));
            SyncEngine engine = new(new LocalFileScanner(), new FakeRemoteTreeCrawler(RemoteTree(remote)), remoteFiles, stateStore);

            SyncRunResult first = await engine.RunOnceAsync(Pair(mode));
            string copyPath = Path.GetFileName(Directory.GetFiles(_root, "*Cotton conflict*").Single());
            await engine.RunOnceAsync(Pair(mode));

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            SyncStateEntry? copyEntry = await stateStore.GetAsync("pair-a", copyPath);
            Assert.Multiple(() =>
            {
                Assert.That(first.DeferredLocalPaths, Is.EqualTo(new[] { copyPath }));
                Assert.That(first.RequiresUserAction, Is.False);
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo("remote edit"));
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*").Select(File.ReadAllText), Is.EqualTo(new[] { "local edit" }));
                Assert.That(remoteFiles.Uploads.Select(static upload => upload.RelativePath), Is.EqualTo(new[] { copyPath }));
                Assert.That(remoteFiles.Uploads.Select(static upload => upload.ExistingRemoteFile), Is.All.Null);
                Assert.That(entry?.LocalContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(entry?.RemoteContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(copyEntry?.RemoteContentHash, Is.EqualTo(HashText("local edit")));
            });
        }

        [Test]
        public async Task RunOnceAsync_LeavesLocalEditInPlaceWhenConflictDownloadFails()
        {
            const string relativePath = "report.txt";
            (FakeRemoteFileSynchronizer remoteFiles, NodeFileManifestDto remote) = CreateConflict(relativePath);
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(
                stateStore, relativePath, HashText("original"), RemoteFile(relativePath, HashText("original"), remote.Id));
            SyncEngine engine = new(new LocalFileScanner(), new FakeRemoteTreeCrawler(RemoteTree(remote)), remoteFiles, stateStore);
            remoteFiles.BeforeDownload = static _ =>
                throw new HttpRequestException("unavailable", null, HttpStatusCode.ServiceUnavailable);

            await engine.RunOnceAsync(Pair());
            string contentAfterFailure = await File.ReadAllTextAsync(Path.Combine(_root, relativePath));
            int copiesAfterFailure = Directory.GetFiles(_root, "*Cotton conflict*").Length;
            remoteFiles.BeforeDownload = null;
            await engine.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(contentAfterFailure, Is.EqualTo("local edit"));
                Assert.That(copiesAfterFailure, Is.Zero);
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo("remote edit"));
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*").Select(File.ReadAllText), Is.EqualTo(new[] { "local edit" }));
            });
        }

        [Test]
        public async Task RunOnceAsync_WaitsForLocalEditToSettleBeforeResolvingConflict()
        {
            const string relativePath = "report.txt";
            (FakeRemoteFileSynchronizer remoteFiles, NodeFileManifestDto remote) = CreateConflict(relativePath);
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(
                stateStore, relativePath, HashText("original"), RemoteFile(relativePath, HashText("original"), remote.Id));
            SyncEngine engine = new(new LocalFileScanner(), new FakeRemoteTreeCrawler(RemoteTree(remote)), remoteFiles, stateStore);
            File.SetLastWriteTimeUtc(Path.Combine(_root, relativePath), DateTime.UtcNow);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(), new SyncRunOptions { MinimumLocalUploadAge = TimeSpan.FromHours(1) });

            Assert.Multiple(() =>
            {
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { relativePath }));
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo("local edit"));
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*"), Is.Empty);
            });
        }

        private (FakeRemoteFileSynchronizer RemoteFiles, NodeFileManifestDto Remote) CreateConflict(string relativePath)
        {
            WriteFile(relativePath, "local edit");
            byte[] remoteContent = Encoding.UTF8.GetBytes("remote edit");
            NodeFileManifestDto remote = RemoteFile(relativePath, Hash(remoteContent), sizeBytes: remoteContent.Length);
            return (new FakeRemoteFileSynchronizer { Downloads = { [remote.Id] = remoteContent } }, remote);
        }
    }
}
