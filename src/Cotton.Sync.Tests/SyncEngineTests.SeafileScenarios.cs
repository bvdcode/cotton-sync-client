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

        [Test]
        public async Task RunOnceAsync_InitialSyncStoresLocalTimestampInBaseline()
        {
            const string relativePath = "Library/initial-book.txt";
            const string content = "same-content";
            DateTime localTimestamp = new(2026, 6, 2, 15, 0, 0, DateTimeKind.Utc);
            WriteFile(relativePath, content);
            LocalFileSnapshot local = LocalFile(relativePath, content);
            local.LastWriteUtc = localTimestamp;
            NodeFileManifestDto remote = RemoteFile(relativePath, local.ContentHash, sizeBytes: local.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? baseline = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(result.Activities, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(baseline, Is.Not.Null);
                Assert.That(baseline!.LocalLastWriteUtc, Is.EqualTo(localTimestamp));
                Assert.That(baseline.LocalContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(baseline.RemoteFileId, Is.EqualTo(remote.Id));
            });
        }

        [Test]
        public async Task RunOnceAsync_SeafileCreateUpdateAndNestedCopySequencePreservesAllFiles()
        {
            const string primaryPath = "test/1.txt";
            WriteFile(primaryPath, "111");
            LocalFileSnapshot firstLocal = LocalFile(primaryPath, "111");
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine firstRun = CreateEngine(
                new FakeLocalFileScanner(firstLocal),
                EmptyRemoteTree(),
                remoteFiles,
                out _);
            await firstRun.RunOnceAsync(Pair());
            NodeFileManifestDto firstRemote = remoteFiles.Uploads.Single().ReturnedFile;

            WriteFile(primaryPath, "111222");
            LocalFileSnapshot updatedLocal = LocalFile(primaryPath, "111222");
            SyncEngine secondRun = CreateEngine(
                new FakeLocalFileScanner(updatedLocal),
                RemoteTree(firstRemote),
                remoteFiles,
                out SqliteSyncStateStore secondStateStore);
            await secondRun.RunOnceAsync(Pair());
            NodeFileManifestDto updatedRemote = remoteFiles.Uploads.Last().ReturnedFile;
            SyncStateEntry? secondState = await secondStateStore.GetAsync("pair-a", primaryPath);
            Assert.Multiple(() =>
            {
                Assert.That(secondState?.RemoteContentHash, Is.EqualTo(updatedRemote.ContentHash));
                Assert.That(secondState?.RemoteETag, Is.EqualTo(updatedRemote.ETag));
            });

            WriteFile("test/1/1.txt", "111");
            WriteFile("test/1/2/2.txt", "222");
            WriteFile("empty/test.md", "dddddddddddddddddddddd");
            FakeLocalFileScanner finalScanner = new(
                updatedLocal,
                LocalFile("test/1/1.txt", "111"),
                LocalFile("test/1/2/2.txt", "222"),
                LocalFile("empty/test.md", "dddddddddddddddddddddd"));
            finalScanner.Directories.Add(LocalDirectory("test"));
            finalScanner.Directories.Add(LocalDirectory("test/1"));
            finalScanner.Directories.Add(LocalDirectory("test/1/2"));
            finalScanner.Directories.Add(LocalDirectory("empty"));
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            SyncEngine finalRun = CreateEngine(
                finalScanner,
                RemoteTree(updatedRemote),
                remoteFiles,
                out _,
                remoteDirectories);

            SyncRunResult result = await finalRun.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EquivalentTo(new[]
                {
                    primaryPath,
                    primaryPath,
                    "test/1/1.txt",
                    "test/1/2/2.txt",
                    "empty/test.md",
                }));
                Assert.That(remoteDirectories.Creates.Select(create => create.Name), Is.EquivalentTo(new[]
                {
                    "test",
                    "1",
                    "2",
                    "empty",
                }));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }
    }
}
