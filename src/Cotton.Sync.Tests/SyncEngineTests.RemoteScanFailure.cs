// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WhenRemoteTreeScanFailsPreservesLocalFilesAndBaseline()
        {
            const string relativePath = "Library/book.txt";
            const string content = "local content that must survive a cloud outage";
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText(content));
            LocalFileSnapshot local = LocalFile(relativePath, content);
            WriteFile(relativePath, content);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(stateStore, relativePath, local.ContentHash, remote, local.SizeBytes);
            SyncEngine engine = new(
                new FakeLocalFileScanner(local),
                new FailingRemoteTreeCrawler(),
                remoteFiles,
                stateStore);

            CottonApiException? failure = Assert.ThrowsAsync<CottonApiException>(
                () => engine.RunOnceAsync(Pair()));

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(failure!.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo(content));
                Assert.That(state?.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(state?.RemoteContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
            });
        }

        private class FailingRemoteTreeCrawler : IRemoteTreeCrawler
        {
            public Task<RemoteTreeSnapshot> CrawlAsync(Guid rootNodeId, CancellationToken cancellationToken = default)
            {
                throw new CottonApiException(
                    HttpStatusCode.ServiceUnavailable,
                    null,
                    "Remote tree is temporarily unavailable.");
            }
        }
    }
}
