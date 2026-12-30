// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WhenLocalAndRemoteMatchDoesNotTransferOrRewriteBaseline()
        {
            const string relativePath = "Docs/unchanged.txt";
            const string content = "unchanged-content";
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText(content), sizeBytes: content.Length);
            LocalFileSnapshot local = LocalFile(relativePath, content);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, relativePath, local.ContentHash, remote, local.SizeBytes);
            SyncStateEntry? before = await stateStore.GetAsync("pair-a", relativePath);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? after = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Activities, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(after, Is.Not.Null);
                Assert.That(after!.RemoteFileId, Is.EqualTo(before!.RemoteFileId));
                Assert.That(after.LocalContentHash, Is.EqualTo(before.LocalContentHash));
                Assert.That(after.RemoteContentHash, Is.EqualTo(before.RemoteContentHash));
                Assert.That(after.SyncedAtUtc, Is.EqualTo(before.SyncedAtUtc));
            });
        }

        [Test]
        public async Task RunOnceAsync_PhysicallyReplacedIdenticalFileDoesNotTransfer()
        {
            const string relativePath = "Docs/replaced.txt";
            const string content = "same-content";
            WriteFile(relativePath, content);
            LocalFileSnapshot initial = LocalFile(relativePath, content);
            NodeFileManifestDto remote = RemoteFile(relativePath, initial.ContentHash, sizeBytes: initial.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new LocalFileScanner(),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, relativePath, initial.ContentHash, remote, initial.SizeBytes);

            string fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string replacementPath = fullPath + ".replacement";
            await File.WriteAllTextAsync(replacementPath, content);
            File.Move(replacementPath, fullPath, overwrite: true);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(result.Activities, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(File.ReadAllText(fullPath), Is.EqualTo(content));
            });
        }
    }
}
