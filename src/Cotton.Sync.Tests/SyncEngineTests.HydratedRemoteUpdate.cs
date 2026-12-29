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
        [TestCase("new")]
        [TestCase("new downloaded content")]
        [TestCase("new server content with a larger size")]
        public async Task RunOnceAsync_WithWindowsVirtualFilesDownloadsRemoteChangeForHydratedFile(string newContent)
        {
            const string relativePath = "Library/downloaded.txt";
            const string oldContent = "old downloaded content";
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

        [TestCase("local edit same size........")]
        [TestCase("short")]
        [TestCase("a much longer local edit after download")]
        public async Task RunOnceAsync_AfterHydratedRemoteUpdateLocalEditUploadsWithoutConflict(string localEdit)
        {
            const string relativePath = "Library/downloaded-then-edited.txt";
            const string oldContent = "old content";
            const string serverContent = "server content at a new size";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto oldRemote = RemoteFile(
                relativePath,
                HashText(oldContent),
                remoteFileId,
                Encoding.UTF8.GetByteCount(oldContent));
            NodeFileManifestDto currentRemote = RemoteFile(
                relativePath,
                HashText(serverContent),
                remoteFileId,
                Encoding.UTF8.GetByteCount(serverContent));
            WriteFile(relativePath, oldContent);
            LocalFileSnapshot local = LocalFile(relativePath, oldContent);
            local.LastWriteUtc = oldRemote.UpdatedAt;
            FakeLocalFileScanner scanner = new(local);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteFileId] = Encoding.UTF8.GetBytes(serverContent);
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(currentRemote),
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: new FakeRemoteFilePlaceholderWriter());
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

            SyncRunResult downloadResult = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));
            WriteFile(relativePath, localEdit);
            LocalFileSnapshot editedLocal = LocalFile(relativePath, localEdit);
            editedLocal.LastWriteUtc = currentRemote.UpdatedAt.AddMinutes(1);
            scanner.Files[0] = editedLocal;
            remoteFiles.Downloads.Clear();

            SyncRunResult uploadResult = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            Assert.Multiple(() =>
            {
                Assert.That(downloadResult.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Downloaded }));
                Assert.That(uploadResult.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Uploaded }));
                Assert.That(remoteFiles.Uploads.Last().ExistingRemoteFile?.Id, Is.EqualTo(remoteFileId));
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories), Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo(localEdit));
            });
        }
    }
}
