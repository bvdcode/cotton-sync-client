// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_UploadsAppendAfterPageBoundaryWithoutTruncation()
        {
            const string relativePath = "page-boundary.txt";
            string originalContent = new string('p', 4096);
            string updatedContent = originalContent + "-appended";
            byte[] originalBytes = Encoding.UTF8.GetBytes(originalContent);
            LocalFileSnapshot local = LocalFile(relativePath, updatedContent);
            NodeFileManifestDto remote = RemoteFile(relativePath, Hash(originalBytes), sizeBytes: originalBytes.Length);
            FakeRemoteFileSynchronizer remoteFiles = new FakeRemoteFileSynchronizer();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, relativePath, remote.ContentHash, remote, originalBytes.Length);

            SyncRunResult result = await engine.RunOnceAsync(Pair());
            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Uploaded }));
                Assert.That(remoteFiles.Uploads, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Uploads[0].LocalFile.SizeBytes, Is.EqualTo(updatedContent.Length));
                Assert.That(remoteFiles.Uploads[0].LocalFile.ContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(entry?.LocalContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(entry?.RemoteContentHash, Is.EqualTo(local.ContentHash));
            });
        }
    }
}
