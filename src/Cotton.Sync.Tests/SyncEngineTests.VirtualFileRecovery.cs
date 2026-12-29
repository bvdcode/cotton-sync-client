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
        public async Task RunOnceAsync_WithWindowsVirtualFilesRecoversAfterTransientDownloadFailureWithoutStalePartial()
        {
            const string relativePath = "network-drop-online-only.txt";
            WriteFile(relativePath, "local-before-server-error");
            LocalFileSnapshot local = LocalFile(relativePath, "local-before-server-error");
            byte[] remoteContent = Encoding.UTF8.GetBytes("remote");
            NodeFileManifestDto remote = RemoteFile(relativePath, Hash(remoteContent), sizeBytes: remoteContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.PartialDownloadFailureIds.Add(remote.Id);
            remoteFiles.Downloads[remote.Id] = remoteContent;
            FakeRemoteFilePlaceholderWriter materializationObserver = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(
                stateStore,
                relativePath,
                local.ContentHash,
                RemoteFile(relativePath, local.ContentHash, remote.Id));
            SyncEngine firstRun = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore,
                remoteFilePlaceholderWriter: materializationObserver);

            SyncRunResult firstResult = await firstRun.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? failedEntry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(firstResult.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Skipped }));
                Assert.That(firstResult.DeferredLocalPaths, Is.EqualTo(new[] { relativePath }));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo("local-before-server-error"));
                Assert.That(failedEntry, Is.Not.Null);
                Assert.That(failedEntry!.LocalContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(failedEntry.RemoteContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(materializationObserver.CompletedFileMaterializationRequests, Is.Empty);
            });

            remoteFiles.PartialDownloadFailureIds.Clear();
            SyncEngine secondRun = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore,
                remoteFilePlaceholderWriter: materializationObserver);

            SyncRunResult secondResult = await secondRun.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? recoveredEntry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(secondResult.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Downloaded }));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo("remote"));
                Assert.That(recoveredEntry, Is.Not.Null);
                Assert.That(recoveredEntry!.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(recoveredEntry.LocalContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(recoveredEntry.RemoteContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(materializationObserver.CompletedFileMaterializationRequests, Has.Count.EqualTo(1));
            });
        }
    }
}
