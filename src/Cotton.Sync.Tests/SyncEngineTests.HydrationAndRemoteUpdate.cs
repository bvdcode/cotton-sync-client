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
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteEmptyFileUpdateDownloadsNewContent(
            SyncPairMaterializationMode mode)
        {
            const string relativePath = "Docs/empty.xlsx";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto emptyRemote = RemoteFile(relativePath, HashText(string.Empty), remoteFileId, sizeBytes: 0);
            NodeFileManifestDto populatedRemote = RemoteFile(relativePath, HashText("server-content"), remoteFileId, sizeBytes: 14);
            LocalFileSnapshot local = LocalFile(relativePath, string.Empty);
            WriteFile(relativePath, string.Empty);
            FakeLocalFileScanner scanner = new(local);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteFileId] = [];
            SyncEngine engine = CreateEngine(scanner, remoteFiles, out SqliteSyncStateStore stateStore, RemoteTree(emptyRemote), RemoteTree(populatedRemote));

            await engine.RunOnceAsync(Pair(mode));

            remoteFiles.Downloads[remoteFileId] = Encoding.UTF8.GetBytes("server-content");
            SyncRunResult result = await engine.RunOnceAsync(Pair(mode));

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteFileId }));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo("server-content"));
                Assert.That(state?.RemoteContentHash, Is.EqualTo(populatedRemote.ContentHash));
                Assert.That(state?.LocalContentHash, Is.EqualTo(populatedRemote.ContentHash));
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteFileUpdateToEmptyContentDownloadsZeroByteFile(
            SyncPairMaterializationMode mode)
        {
            const string relativePath = "Docs/report.txt";
            const string baselineContent = "server-content";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto currentRemote = RemoteFile(
                relativePath,
                HashText(string.Empty),
                remoteFileId,
                sizeBytes: 0);
            LocalFileSnapshot local = LocalFile(relativePath, baselineContent);
            WriteFile(relativePath, baselineContent);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteFileId] = [];
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(currentRemote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(
                relativePath,
                HashText(baselineContent),
                remoteFileId,
                baselineContent.Length);
            await InsertBaselineAsync(stateStore, relativePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode));

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteFileId }));
                Assert.That(new FileInfo(Path.Combine(_root, relativePath)).Length, Is.Zero);
                Assert.That(state?.RemoteContentHash, Is.EqualTo(currentRemote.ContentHash));
                Assert.That(state?.LocalContentHash, Is.EqualTo(currentRemote.ContentHash));
                Assert.That(state?.LocalSizeBytes, Is.Zero);
                Assert.That(state?.RemoteSizeBytes, Is.Zero);
            });
        }

        [TestCase(SyncPlaceholderHydrationState.RemoteOnly, false)]
        [TestCase(SyncPlaceholderHydrationState.Dehydrated, false)]
        [TestCase(SyncPlaceholderHydrationState.RemoteOnly, true)]
        public async Task RunOnceAsync_RemoteUpdateAfterPreviousVersionHydrationDoesNotCreateFalseConflict(
            SyncPlaceholderHydrationState hydrationState,
            bool userEdited)
        {
            const string path = "Docs/document.txt";
            const string previousContent = "previous remote content";
            const string newContent = "new remote";
            string localContent = previousContent;
            if (userEdited)
            {
                localContent = "a real local edit";
            }
            WriteFile(path, localContent);
            Guid id = Guid.NewGuid();
            NodeFileManifestDto previous = RemoteFile(path, HashText(previousContent), id,
                sizeBytes: Encoding.UTF8.GetByteCount(previousContent));
            NodeFileManifestDto current = RemoteFile(path, HashText(newContent), id,
                sizeBytes: Encoding.UTF8.GetByteCount(newContent));
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[id] = Encoding.UTF8.GetBytes(newContent);
            SyncEngine engine = CreateEngine(new LocalFileScanner(), RemoteTree(current), remoteFiles,
                out SqliteSyncStateStore store);
            await InsertPlaceholderBaselineAsync(store, path, previous, hydrationState);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? state = await store.GetAsync("pair-a", path);
            string[] conflicts = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(state!.RemoteFileId, Is.EqualTo(id));
                Assert.That(state.RemoteContentHash, Is.EqualTo(current.ContentHash));
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { id }));
            });
            if (userEdited)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(conflicts, Has.Length.EqualTo(1));
                    Assert.That(File.ReadAllText(Path.Combine(_root, "Docs", "document.txt")), Is.EqualTo(newContent));
                    Assert.That(File.ReadAllText(conflicts.Single()), Is.EqualTo(localContent));
                    Assert.That(result.Activities.Any(activity => activity.Kind == SyncActivityKind.Conflict), Is.True);
                });
                return;
            }
            Assert.Multiple(() =>
            {
                Assert.That(conflicts, Is.Empty);
                Assert.That(File.ReadAllText(Path.Combine(_root, "Docs", "document.txt")), Is.EqualTo(newContent));
                Assert.That(state!.LocalContentHash, Is.EqualTo(current.ContentHash));
                Assert.That(state.LocalSizeBytes, Is.EqualTo(current.SizeBytes));
                Assert.That(result.Activities.Any(activity => activity.Kind == SyncActivityKind.Conflict), Is.False);
                Assert.That(result.Activities.Any(activity => activity.Kind == SyncActivityKind.Downloaded), Is.True);
            });
        }
    }
}
