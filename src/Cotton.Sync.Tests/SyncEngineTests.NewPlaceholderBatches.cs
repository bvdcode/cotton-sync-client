// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task InterruptedFirstSync_ContinuesInBatchesAfterUploadingLocalFiles()
        {
            const int cloudFileCount = 600;
            NodeFileManifestDto[] remoteFiles = Enumerable.Range(0, cloudFileCount)
                .Select(index => RemoteFile($"cloud-{index:D4}.bin", HashText("cloud " + index), sizeBytes: 100))
                .ToArray();
            CountingWriteStateStore store = new(new SqliteSyncStateStore(_databasePath));
            FakeRemoteFileSynchronizer files = new();
            int uploadsBeforeFirstBatch = -1;
            using ObservedBatchPlaceholderWriter writer = new(() =>
                Interlocked.CompareExchange(ref uploadsBeforeFirstBatch, files.Uploads.Count, -1));
            FakeLocalFileScanner scanner = new(
                LocalFile("mine.txt", "mine"),
                CloudFilesPlaceholderLocal("cloud-0003.bin", 100));
            SyncEngine engine = new(
                scanner,
                new PathOnlyRemoteTreeCrawler(RemoteTree(remoteFiles)),
                files,
                store,
                remoteFilePlaceholderWriter: writer);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { AllowInitialVirtualFilesStreaming = false });

            IReadOnlyList<SyncStateEntry> saved = await store.LoadPairAsync(Pair().SyncPairId);
            Assert.Multiple(() =>
            {
                Assert.That(uploadsBeforeFirstBatch, Is.EqualTo(1));
                Assert.That(writer.CreatedPaths, Is.EquivalentTo(remoteFiles.Select(static file => file.Name)));
                Assert.That(writer.SingleCalls, Is.Zero);
                Assert.That(writer.CreatedOutsidePopulation, Is.False);
                Assert.That(writer.ActivePopulations, Is.Zero);
                Assert.That(saved, Has.Count.EqualTo(cloudFileCount + 1));
                Assert.That(saved.Count(static entry => entry.PlaceholderIdentity is not null), Is.EqualTo(cloudFileCount));
                Assert.That(store.WriteCalls, Is.LessThan(10));
                Assert.That(
                    result.Activities.Count(static activity => activity.Kind == SyncActivityKind.PlaceholderCreated),
                    Is.GreaterThan(0));
            });
        }

        [Test]
        public async Task InterruptedPlaceholderBatches_KeepWhatWasAlreadyCreated()
        {
            NodeFileManifestDto[] remoteFiles = Enumerable.Range(0, 6)
                .Select(index => RemoteFile($"cloud-{index}.bin", HashText("cloud " + index), sizeBytes: 100))
                .ToArray();
            SqliteSyncStateStore store = new(_databasePath);
            using CancellationTokenSource cancellation = new();
            using ObservedBatchPlaceholderWriter writer = new(cancellation.Cancel);
            SyncEngine engine = new(
                new FakeLocalFileScanner(),
                new PathOnlyRemoteTreeCrawler(RemoteTree(remoteFiles)),
                new FakeRemoteFileSynchronizer(),
                store,
                remoteFilePlaceholderWriter: writer);

            Assert.That(
                async () => await engine.RunOnceAsync(
                    Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                    new SyncRunOptions
                    {
                        AllowInitialVirtualFilesStreaming = false,
                        InitialVirtualFilesPlaceholderBatchSize = 2,
                        InitialVirtualFilesPlaceholderConcurrency = 1,
                    },
                    cancellation.Token),
                Throws.InstanceOf<OperationCanceledException>());

            IReadOnlyList<SyncStateEntry> saved = await store.LoadPairAsync(Pair().SyncPairId);
            Assert.That(saved.Select(static entry => entry.RelativePath), Is.EquivalentTo(writer.CreatedPaths));
            Assert.That(saved, Has.Count.EqualTo(2));
        }

        private class CountingWriteStateStore(ISyncStateStore inner) : DelegatingStateStore(inner), ISyncStateStore
        {
            private readonly ISyncStateStore _inner = inner;

            public int WriteCalls { get; private set; }

            public override Task UpsertAsync(SyncStateEntry entry, CancellationToken cancellationToken = default)
            {
                WriteCalls++;
                return _inner.UpsertAsync(entry, cancellationToken);
            }

            public Task UpsertManyAsync(
                IReadOnlyCollection<SyncStateEntry> entries,
                CancellationToken cancellationToken = default)
            {
                WriteCalls++;
                return _inner.UpsertManyAsync(entries, cancellationToken);
            }
        }

        private class ObservedBatchPlaceholderWriter(Action batchStarting)
            : IRemoteFilePlaceholderBatchWriter, IRemoteFilePlaceholderPopulationObserver, IDisposable
        {
            private readonly object _gate = new();
            private readonly List<string> _createdPaths = [];

            public IReadOnlyList<string> CreatedPaths => _createdPaths;

            public int SingleCalls { get; private set; }

            public int ActivePopulations { get; private set; }

            public bool CreatedOutsidePopulation { get; private set; }

            public IDisposable BeginPopulation(string syncPairId, string localRootPath)
            {
                ActivePopulations++;
                return this;
            }

            public void Dispose()
            {
                ActivePopulations--;
            }

            public Task<RemoteFilePlaceholderResult> CreatePlaceholderAsync(
                RemoteFilePlaceholderRequest request,
                CancellationToken cancellationToken = default)
            {
                SingleCalls++;
                return Task.FromResult(new RemoteFilePlaceholderResult([1]));
            }

            public Task<IReadOnlyList<RemoteFilePlaceholderBatchResult>> CreatePlaceholdersAsync(
                IReadOnlyList<RemoteFilePlaceholderRequest> requests,
                CancellationToken cancellationToken = default)
            {
                batchStarting();
                lock (_gate)
                {
                    CreatedOutsidePopulation |= ActivePopulations == 0;
                    _createdPaths.AddRange(requests.Select(static request => request.RelativePath));
                }

                return Task.FromResult<IReadOnlyList<RemoteFilePlaceholderBatchResult>>(
                    requests
                        .Select(static request => RemoteFilePlaceholderBatchResult.Success(
                            request,
                            new RemoteFilePlaceholderResult([1])))
                        .ToArray());
            }
        }
    }
}
