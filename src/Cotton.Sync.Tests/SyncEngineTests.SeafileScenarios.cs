// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_AddDeleteAddSequenceRecreatesRemoteFile()
        {
            const string relativePath = "test/1.txt";
            const string content = "aaaaaaaa";
            WriteFile(relativePath, content);
            LocalFileSnapshot local = LocalFile(relativePath, content);
            FakeLocalFileScanner scanner = new(local);
            FakeRemoteFileSynchronizer remoteFiles = new();

            SyncEngine firstRun = CreateEngine(
                scanner,
                EmptyRemoteTree(),
                remoteFiles,
                out _);
            SyncRunResult firstResult = await firstRun.RunOnceAsync(Pair());
            NodeFileManifestDto uploaded = remoteFiles.Uploads.Single().ReturnedFile;

            scanner.Files.Clear();
            File.Delete(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            SyncEngine secondRun = CreateEngine(
                scanner,
                RemoteTree(uploaded),
                remoteFiles,
                out _);
            SyncRunResult secondResult = await secondRun.RunOnceAsync(Pair());

            WriteFile(relativePath, content);
            scanner.Files.Add(LocalFile(relativePath, content));
            SyncEngine thirdRun = CreateEngine(
                scanner,
                EmptyRemoteTree(),
                remoteFiles,
                out _);
            SyncRunResult thirdResult = await thirdRun.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(firstResult.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Uploaded));
                Assert.That(secondResult.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.DeletedRemote));
                Assert.That(thirdResult.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Uploaded));
                Assert.That(remoteFiles.Uploads, Has.Count.EqualTo(2));
                Assert.That(remoteFiles.Deletes, Has.Count.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo(content));
            });
        }

        [Test]
        public async Task RunOnceAsync_RefreshesBaselineWhenOnlyLocalTimestampChanges()
        {
            const string relativePath = "Library/book.txt";
            const string content = "same-content";
            DateTime baselineTimestamp = new(2026, 6, 2, 13, 0, 0, DateTimeKind.Utc);
            DateTime updatedTimestamp = new(2026, 6, 2, 14, 0, 0, DateTimeKind.Utc);
            WriteFile(relativePath, content);
            LocalFileSnapshot local = LocalFile(relativePath, content);
            local.LastWriteUtc = updatedTimestamp;
            NodeFileManifestDto remote = RemoteFile(relativePath, local.ContentHash, sizeBytes: local.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, relativePath, local.ContentHash, remote, local.SizeBytes);
            SyncStateEntry? baseline = await stateStore.GetAsync("pair-a", relativePath);
            Assert.That(baseline, Is.Not.Null);
            baseline!.LocalLastWriteUtc = baselineTimestamp;
            await stateStore.UpsertAsync(baseline);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? updated = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(result.Activities, Is.Empty);
                Assert.That(updated?.LocalLastWriteUtc, Is.EqualTo(updatedTimestamp));
            });
        }
    }
}
