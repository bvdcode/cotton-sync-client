// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        private const int ExpectedConcurrentUploads = 4;

        [Test]
        public async Task NewSmallFiles_AreUploadedTogetherAndReportedInOrder()
        {
            LocalFileSnapshot[] files = Enumerable.Range(0, 20)
                .Select(index => LocalFile($"photo-{index:D2}.txt", "photo " + index))
                .ToArray();
            CountingWriteStateStore store = new(new SqliteSyncStateStore(_databasePath));
            ConcurrentUploadSynchronizer remoteFiles = new();
            List<SyncTransferProgress> transfers = [];
            SyncEngine engine = new(new FakeLocalFileScanner(files), new PathOnlyRemoteTreeCrawler(EmptyRemoteTree()), remoteFiles, store);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(),
                new SyncRunOptions { TransferProgress = new RecordingProgress<SyncTransferProgress>(transfers.Add) });

            string[] paths = files.Select(static file => file.RelativePath).ToArray();
            IReadOnlyList<SyncStateEntry> saved = await store.LoadPairAsync(Pair().SyncPairId);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.MaximumRunning, Is.EqualTo(ExpectedConcurrentUploads));
                Assert.That(result.Activities.Select(static activity => activity.RelativePath), Is.EqualTo(paths));
                Assert.That(
                    transfers.Where(static transfer => transfer.IsCompleted).Select(static transfer => transfer.RelativePath),
                    Is.EqualTo(paths));
                Assert.That(
                    transfers.Select(static transfer => transfer.RelativePath),
                    Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
                Assert.That(saved.Select(static entry => entry.RelativePath), Is.EquivalentTo(paths));
                Assert.That(saved.Select(static entry => entry.RemoteFileId), Has.None.Null);
                Assert.That(store.WriteCalls, Is.LessThanOrEqualTo(files.Length));
            });
        }

        [Test]
        public void FailedUpload_KeepsTheResultOfUploadsAlreadyRunning()
        {
            LocalFileSnapshot[] files = Enumerable.Range(0, ExpectedConcurrentUploads)
                .Select(index => LocalFile($"photo-{index}.txt", "photo " + index))
                .ToArray();
            SqliteSyncStateStore store = new(_databasePath);
            ConcurrentUploadSynchronizer remoteFiles = new() { RejectedPath = files[0].RelativePath };
            SyncEngine engine = new(new FakeLocalFileScanner(files), new PathOnlyRemoteTreeCrawler(EmptyRemoteTree()), remoteFiles, store);

            Assert.That(
                async () => await engine.RunOnceAsync(Pair()),
                Throws.InvalidOperationException);

            Assert.That(
                async () => (await store.LoadPairAsync(Pair().SyncPairId)).Select(static entry => entry.RelativePath),
                Is.EquivalentTo(files.Skip(1).Select(static file => file.RelativePath)));
        }

        [Test]
        public async Task CanceledAfterUpload_SavesEveryFinishedFileOnce()
        {
            LocalFileSnapshot[] files = Enumerable.Range(0, 10)
                .Select(index => LocalFile($"photo-{index}.txt", "photo " + index))
                .ToArray();
            SqliteSyncStateStore store = new(_databasePath);
            using CancellationTokenSource cancellation = new();
            SyncEngine engine = new(
                new FakeLocalFileScanner(files),
                new PathOnlyRemoteTreeCrawler(EmptyRemoteTree()),
                new ConcurrentUploadSynchronizer(),
                store);

            Assert.That(
                async () => await engine.RunOnceAsync(
                    Pair(),
                    new SyncRunOptions
                    {
                        ActivityProgress = new RecordingProgress<SyncActivity>(_ => cancellation.Cancel()),
                    },
                    cancellation.Token),
                Throws.InstanceOf<OperationCanceledException>());

            IReadOnlyList<SyncStateEntry> saved = await store.LoadPairAsync(Pair().SyncPairId);
            Assert.That(
                saved.Select(static entry => entry.RelativePath),
                Is.EquivalentTo(files.Take(ExpectedConcurrentUploads).Select(static file => file.RelativePath)));
        }

        [Test]
        public async Task FilesThatSettleDuringTheRun_AreUploadedTogether()
        {
            LocalFileSnapshot[] files = Enumerable.Range(0, 16)
                .Select(index => LocalFile($"photo-{index:D2}.txt", "photo " + index))
                .ToArray();
            DateTime startedAtUtc = DateTime.UtcNow;
            foreach (LocalFileSnapshot file in files)
            {
                file.LastWriteUtc = startedAtUtc;
            }

            files[0].LastWriteUtc = startedAtUtc.AddMinutes(-1);
            ConcurrentUploadSynchronizer remoteFiles = new();
            SyncEngine engine = new(
                new FakeLocalFileScanner(files),
                new PathOnlyRemoteTreeCrawler(EmptyRemoteTree()),
                remoteFiles,
                new SqliteSyncStateStore(_databasePath));

            SyncRunResult first = await engine.RunOnceAsync(
                Pair(), new SyncRunOptions { MinimumLocalUploadAge = TimeSpan.FromMinutes(1) });
            int firstMaximum = remoteFiles.MaximumRunning;
            SyncRunResult second = await engine.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(first.DeferredLocalPaths, Has.Count.EqualTo(files.Length - 1));
                Assert.That(firstMaximum, Is.EqualTo(1));
                Assert.That(second.DeferredLocalPaths, Is.Empty);
                Assert.That(remoteFiles.MaximumRunning, Is.EqualTo(ExpectedConcurrentUploads));
            });
        }

        [Test]
        public async Task MissingOnlineFile_HoldsBackOnlyItsPossibleCopy()
        {
            NodeFileManifestDto missing = RemoteFile("Archive/original.bin", HashText("original"), sizeBytes: 8);
            LocalFileSnapshot possibleCopy = LocalFile("photo-05-copy.txt", "original");
            LocalFileSnapshot[] files = Enumerable.Range(0, 12)
                .Select(index => LocalFile($"photo-{index:D2}.txt", "photo " + index))
                .ToArray();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, "Archive/original.bin", missing);
            ConcurrentUploadSynchronizer remoteFiles = new();
            SyncEngine engine = new(
                new FakeLocalFileScanner([.. files, possibleCopy]),
                new DescendantPathRemoteTreeCrawler(RemoteTree(missing)),
                remoteFiles,
                store);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.MaximumRunning, Is.EqualTo(ExpectedConcurrentUploads));
                Assert.That(
                    result.Activities.Where(static activity => activity.Kind == SyncActivityKind.Uploaded)
                        .Select(static activity => activity.RelativePath),
                    Is.EqualTo(files.Select(static file => file.RelativePath)));
                Assert.That(
                    result.Activities.Where(static activity => activity.Kind == SyncActivityKind.Skipped)
                        .Select(static activity => activity.RelativePath),
                    Does.Contain(possibleCopy.RelativePath));
            });
        }

        [Test]
        public async Task NewLargeFiles_AreUploadedOneByOne()
        {
            LocalFileSnapshot[] files = Enumerable.Range(0, 3)
                .Select(index => LocalFile($"video-{index}.txt", "video " + index))
                .ToArray();
            foreach (LocalFileSnapshot file in files)
            {
                file.SizeBytes = 64 * 1024 * 1024;
            }

            ConcurrentUploadSynchronizer remoteFiles = new();
            SyncEngine engine = new(
                new FakeLocalFileScanner(files),
                new PathOnlyRemoteTreeCrawler(EmptyRemoteTree()),
                remoteFiles,
                new SqliteSyncStateStore(_databasePath));

            await engine.RunOnceAsync(Pair());

            Assert.That(remoteFiles.MaximumRunning, Is.EqualTo(1));
        }

        private class ConcurrentUploadSynchronizer : IRemoteFileSynchronizer
        {
            private static readonly TimeSpan UploadDuration = TimeSpan.FromMilliseconds(50);
            private readonly FakeRemoteFileSynchronizer _inner = new();
            private readonly Lock _gate = new();
            private int _running;

            public int MaximumRunning { get; private set; }

            public string? RejectedPath { get; init; }

            public async Task<NodeFileManifestDto> UploadFileAsync(
                Guid rootNodeId,
                string relativePath,
                LocalFileSnapshot localFile,
                NodeFileManifestDto? existingRemoteFile = null,
                CancellationToken cancellationToken = default)
            {
                lock (_gate)
                {
                    MaximumRunning = Math.Max(MaximumRunning, ++_running);
                }

                if (relativePath == RejectedPath)
                {
                    await Task.Delay(UploadDuration * 4, CancellationToken.None);
                    throw new InvalidOperationException("rejected");
                }

                await Task.Delay(UploadDuration, CancellationToken.None);
                Task<NodeFileManifestDto> upload;
                lock (_gate)
                {
                    _running--;
                    upload = _inner.UploadFileAsync(
                        rootNodeId, relativePath, localFile, existingRemoteFile, cancellationToken);
                }

                return await upload;
            }

            public Task DownloadFileAsync(
                Guid nodeFileId, Stream destination, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();

            public Task<NodeFileManifestDto> MoveFileAsync(
                Guid rootNodeId, string relativePath, NodeFileManifestDto existingRemoteFile,
                CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task DeleteFileAsync(
                Guid nodeFileId, bool skipTrash = false, string? expectedETag = null,
                CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }
    }
}
