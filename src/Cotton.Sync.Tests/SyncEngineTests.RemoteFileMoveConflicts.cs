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
        public async Task RunOnceAsync_RemoteMoveOntoNewLocalFilePreservesBothVersions()
        {
            const string sourcePath = "Inbox/item.txt";
            const string targetPath = "Archive/item.txt";
            const string baselineContent = "baseline";
            const string localContent = "local target";
            const string remoteContent = "remote moved";
            Guid remoteId = Guid.NewGuid();
            WriteFile(targetPath, localContent);
            LocalFileSnapshot local = LocalFile(targetPath, localContent);
            NodeFileManifestDto remote = RemoteFile(targetPath, HashText(remoteContent), remoteId, remoteContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteId] = System.Text.Encoding.UTF8.GetBytes(remoteContent);
            SyncEngine engine = CreateEngine(new FakeLocalFileScanner(local), RemoteTree(remote), remoteFiles,
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(sourcePath, HashText(baselineContent), remoteId, baselineContent.Length);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string[] conflicts = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            SyncStateEntry? state = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, targetPath)), Is.EqualTo(remoteContent));
                Assert.That(conflicts, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflicts.Single()), Is.EqualTo(localContent));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteId }));
                Assert.That(state, Is.Not.Null);
                Assert.That(state!.RemoteFileId, Is.EqualTo(remoteId));
                Assert.That(state.LocalContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(state.RemoteContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Conflict }));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
        }
    }
}
