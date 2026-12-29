// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WhenLocalAndRemoteMakeSameEditConvergesWithoutConflict()
        {
            const string relativePath = "Docs/same-edit.txt";
            const string baselineContent = "baseline";
            const string editedContent = "same edit";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto baselineRemote = RemoteFile(relativePath, HashText(baselineContent), remoteFileId);
            NodeFileManifestDto editedRemote = RemoteFile(
                relativePath,
                HashText(editedContent),
                remoteFileId,
                Encoding.UTF8.GetByteCount(editedContent));
            WriteFile(relativePath, editedContent);
            LocalFileSnapshot local = LocalFile(relativePath, editedContent);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteFileId] = Encoding.UTF8.GetBytes(editedContent);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(editedRemote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, relativePath, baselineRemote.ContentHash, baselineRemote);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", relativePath);
            string[] conflictFiles = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(result.Activities, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(conflictFiles, Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo(editedContent));
                Assert.That(state?.LocalContentHash, Is.EqualTo(editedRemote.ContentHash));
                Assert.That(state?.RemoteContentHash, Is.EqualTo(editedRemote.ContentHash));
            });
        }

        [Test]
        public async Task RunOnceAsync_WhenRemoteRewritesSameContentKeepsLocalWithoutTransfer()
        {
            const string relativePath = "Docs/same-content.txt";
            const string content = "stable content";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto baselineRemote = RemoteFile(relativePath, HashText(content), remoteFileId);
            NodeFileManifestDto rewrittenRemote = RemoteFile(relativePath, HashText(content), remoteFileId);
            rewrittenRemote.UpdatedAt = baselineRemote.UpdatedAt.AddMinutes(1);
            WriteFile(relativePath, content);
            LocalFileSnapshot local = LocalFile(relativePath, content);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(rewrittenRemote),
                new FakeRemoteFileSynchronizer(),
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, relativePath, baselineRemote.ContentHash, baselineRemote);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(result.Activities, Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo(content));
            });
        }

        [Test]
        public async Task RunOnceAsync_WhenBothSidesCreateDifferentFilesAtSamePathKeepsBothVersions()
        {
            const string relativePath = "Docs/new-file.txt";
            const string localContent = "local new";
            const string remoteContent = "remote new";
            WriteFile(relativePath, localContent);
            LocalFileSnapshot local = LocalFile(relativePath, localContent);
            NodeFileManifestDto committedRemote = RemoteFile(
                relativePath,
                HashText(remoteContent),
                sizeBytes: Encoding.UTF8.GetByteCount(remoteContent));
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.CreateConflictRelativePaths.Add(relativePath);
            remoteFiles.Downloads[committedRemote.Id] = Encoding.UTF8.GetBytes(remoteContent);
            FakeRemoteTreeCrawler remoteCrawler = new(EmptyRemoteTree(), RemoteTree(committedRemote));
            SyncEngine engine = new(
                new FakeLocalFileScanner(local),
                remoteCrawler,
                remoteFiles,
                new SqliteSyncStateStore(_databasePath));

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string[] conflictFiles = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Conflict }));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo(remoteContent));
                Assert.That(conflictFiles, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflictFiles[0]), Is.EqualTo(localContent));
                Assert.That(remoteFiles.Uploads, Is.Empty);
            });
        }
    }
}
