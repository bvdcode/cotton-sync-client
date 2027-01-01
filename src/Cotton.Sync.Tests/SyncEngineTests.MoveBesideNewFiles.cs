// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror, false)]
        [TestCase(SyncPairMaterializationMode.FullMirror, true)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, false)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, true)]
        public async Task RunOnceAsync_MoveBesideFileStillBeingSaved_KeepsTheCloudFile(
            SyncPairMaterializationMode mode, bool full)
        {
            const string sourcePath = "Inbox/document.txt";
            const string targetPath = "Archive/document.txt";
            const string savingPath = "Archive/saving.txt";
            const string content = "document";
            WriteFile(targetPath, content);
            WriteFile(savingPath, "still being saved");
            LocalFileSnapshot target = LocalFile(targetPath, content);
            LocalFileSnapshot saving = LocalFile(savingPath, "still being saved");
            saving.LastWriteUtc = DateTime.UtcNow;
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText(content), sizeBytes: content.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(new FakeLocalFileScanner(target, saving), RemoteTree(remote), remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, sourcePath, remote.ContentHash, remote, content.Length);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode), new SyncRunOptions
            {
                MinimumLocalUploadAge = TimeSpan.FromMinutes(1),
                Scope = full
                    ? SyncRunScope.ForFull([targetPath, savingPath], [sourcePath], [])
                    : SyncRunScope.ForLocalChangedPaths([targetPath, savingPath], [sourcePath]),
            });

            SyncStateEntry? moved = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(moved?.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { savingPath }));
            });
        }
    }
}
