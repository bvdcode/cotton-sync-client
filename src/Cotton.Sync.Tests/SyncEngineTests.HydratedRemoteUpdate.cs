// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesDownloadsRemoteChangeForHydratedFile()
        {
            const string relativePath = "Library/downloaded.txt";
            const string oldContent = "old downloaded content";
            const string newContent = "new server content with a larger size";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto oldRemote = RemoteFile(
                relativePath,
                HashText(oldContent),
                remoteFileId,
                Encoding.UTF8.GetByteCount(oldContent));
            NodeFileManifestDto newRemote = RemoteFile(
                relativePath,
                HashText(newContent),
                remoteFileId,
                Encoding.UTF8.GetByteCount(newContent));
            WriteFile(relativePath, oldContent);
            LocalFileSnapshot local = LocalFile(relativePath, oldContent);
            local.LastWriteUtc = oldRemote.UpdatedAt;
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteFileId] = Encoding.UTF8.GetBytes(newContent);
            SqliteSyncStateStore stateStore = new(_databasePath);
            await stateStore.InitializeAsync();
            await stateStore.UpsertAsync(new SyncStateEntry
            {
                SyncPairId = "pair-a",
                RelativePath = relativePath,
                Kind = SyncEntryKind.File,
                LocalContentHash = local.ContentHash,
                LocalLastWriteUtc = local.LastWriteUtc,
                LocalSizeBytes = local.SizeBytes,
                RemoteNodeId = oldRemote.NodeId,
                RemoteFileId = oldRemote.Id,
                RemoteSizeBytes = oldRemote.SizeBytes,
                RemoteContentHash = oldRemote.ContentHash,
                RemoteETag = oldRemote.ETag,
                PlaceholderIdentity = [0x43, 0x4F, 0x54, 0x54, 0x4F, 0x4E],
                PlaceholderHydrationState = SyncPlaceholderHydrationState.Hydrated,
                SyncedAtUtc = oldRemote.UpdatedAt,
            });
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(newRemote),
                remoteFiles,
                out _,
                remoteFilePlaceholderWriter: new FakeRemoteFilePlaceholderWriter());

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Downloaded }));
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteFileId }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories), Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo(newContent));
            });
        }
    }
}
