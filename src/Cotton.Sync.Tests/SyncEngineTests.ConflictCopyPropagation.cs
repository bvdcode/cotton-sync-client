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
        public async Task RunOnceAsync_UploadsPreservedDirectoryAfterPathTypeConflict()
        {
            const string relativePath = "Project";
            string directoryPath = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(directoryPath);
            await File.WriteAllTextAsync(Path.Combine(directoryPath, "work.txt"), "local work");
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore);

            await engine.RunOnceAsync(Pair());
            await engine.RunOnceAsync(Pair());

            string conflictDirectory = Directory.GetDirectories(_root, "*Cotton conflict*").Single();
            string preservedPath = Path.GetFileName(conflictDirectory) + "/work.txt";
            SyncStateEntry? preservedEntry = await stateStore.GetAsync("pair-a", preservedPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Uploads.Select(static upload => upload.RelativePath), Is.EqualTo(new[] { preservedPath }));
                Assert.That(preservedEntry?.LocalContentHash, Is.EqualTo(HashText("local work")));
            });
        }

        [Test]
        public async Task RunOnceAsync_UploadsEditedConflictCopy()
        {
            const string relativePath = "report (Cotton conflict 20261229T053000Z).txt";
            WriteFile(relativePath, "edited copy");
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("original copy"));
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(stateStore, relativePath, remote.ContentHash, remote);
            SyncEngine engine = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore);

            await engine.RunOnceAsync(Pair());

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Uploads.Select(static upload => upload.RelativePath), Is.EqualTo(new[] { relativePath }));
                Assert.That(entry?.RemoteContentHash, Is.EqualTo(HashText("edited copy")));
            });
        }
    }
}
