// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_RetriesTooEarlyDownloadOnLaterPass()
        {
            string relativePath = "network-too-early-download.txt";
            WriteFile(relativePath, "local-before-server-error");
            LocalFileSnapshot local = LocalFile(relativePath, "local-before-server-error");
            byte[] remoteContent = Encoding.UTF8.GetBytes("remote");
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto remote = RemoteFile(relativePath, Hash(remoteContent), remoteFileId, remoteContent.Length);
            const int tooEarlyStatusCode = 425;
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.DownloadFailureStatuses[remoteFileId] = (HttpStatusCode)tooEarlyStatusCode;
            remoteFiles.Downloads[remoteFileId] = remoteContent;
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(
                stateStore,
                relativePath,
                local.ContentHash,
                RemoteFile(relativePath, local.ContentHash, remoteFileId));
            SyncEngine firstRun = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore);

            SyncRunResult firstResult = await firstRun.RunOnceAsync(Pair());

            remoteFiles.DownloadFailureStatuses.Clear();
            SyncEngine secondRun = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore);
            SyncRunResult result = await secondRun.RunOnceAsync(Pair());

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(firstResult.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Skipped }));
                Assert.That(firstResult.DeferredLocalPaths, Is.EqualTo(new[] { relativePath }));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Downloaded }));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo("remote"));
                Assert.That(entry?.LocalContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(entry?.RemoteContentHash, Is.EqualTo(remote.ContentHash));
            });
        }
    }
}
