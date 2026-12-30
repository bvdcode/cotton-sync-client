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
        public async Task RunOnceAsync_EmptyBaselineLocalEditAndRemoteUpdatePreserveBothVersions(
            SyncPairMaterializationMode mode)
        {
            const string relativePath = "Docs/empty.txt";
            const string localContent = "local edit";
            const string remoteContent = "remote content";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto baselineRemote = RemoteFile(
                relativePath,
                HashText(string.Empty),
                remoteFileId,
                sizeBytes: 0);
            NodeFileManifestDto currentRemote = RemoteFile(
                relativePath,
                HashText(remoteContent),
                remoteFileId,
                Encoding.UTF8.GetByteCount(remoteContent));
            currentRemote.UpdatedAt = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
            WriteFile(relativePath, localContent);
            LocalFileSnapshot local = LocalFile(relativePath, localContent);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteFileId] = Encoding.UTF8.GetBytes(remoteContent);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(currentRemote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(
                stateStore,
                relativePath,
                baselineRemote.ContentHash,
                baselineRemote,
                0);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode));

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", relativePath);
            string[] conflictFiles = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteFileId }));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath)), Is.EqualTo(remoteContent));
                Assert.That(
                    File.GetLastWriteTimeUtc(Path.Combine(_root, relativePath)),
                    Is.EqualTo(currentRemote.UpdatedAt));
                Assert.That(conflictFiles, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflictFiles[0]), Is.EqualTo(localContent));
                Assert.That(state?.RemoteContentHash, Is.EqualTo(currentRemote.ContentHash));
                Assert.That(state?.LocalContentHash, Is.EqualTo(currentRemote.ContentHash));
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_EmptyBaselinePhysicalReplacementAndRemoteUpdatePreserveBothVersions(
            SyncPairMaterializationMode mode)
        {
            const string relativePath = "Docs/replaced-empty.txt";
            const string localContent = "local replacement";
            const string remoteContent = "remote replacement";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto baselineRemote = RemoteFile(
                relativePath,
                HashText(string.Empty),
                remoteFileId,
                sizeBytes: 0);
            NodeFileManifestDto currentRemote = RemoteFile(
                relativePath,
                HashText(remoteContent),
                remoteFileId,
                Encoding.UTF8.GetByteCount(remoteContent));
            currentRemote.UpdatedAt = new DateTime(2026, 12, 30, 0, 1, 0, DateTimeKind.Utc);
            WriteFile(relativePath, string.Empty);
            SyncEngine engine = CreateEngine(
                new LocalFileScanner(),
                RemoteTree(currentRemote),
                new FakeRemoteFileSynchronizer
                {
                    Downloads = { [remoteFileId] = Encoding.UTF8.GetBytes(remoteContent) },
                },
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(
                stateStore,
                relativePath,
                baselineRemote.ContentHash,
                baselineRemote,
                0);

            string fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string replacementPath = fullPath + ".replacement";
            await File.WriteAllTextAsync(replacementPath, localContent);
            File.Move(replacementPath, fullPath, overwrite: true);

            SyncRunResult result = await engine.RunOnceAsync(Pair(mode));

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", relativePath);
            string[] conflictFiles = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(File.ReadAllText(fullPath), Is.EqualTo(remoteContent));
                Assert.That(File.GetLastWriteTimeUtc(fullPath), Is.EqualTo(currentRemote.UpdatedAt));
                Assert.That(conflictFiles, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflictFiles[0]), Is.EqualTo(localContent));
                Assert.That(state?.RemoteContentHash, Is.EqualTo(currentRemote.ContentHash));
                Assert.That(state?.LocalContentHash, Is.EqualTo(currentRemote.ContentHash));
            });
        }
    }
}
