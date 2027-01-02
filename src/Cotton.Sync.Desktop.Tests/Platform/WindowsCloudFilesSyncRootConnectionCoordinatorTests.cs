// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    [Platform(Include = "Win")]
    public class WindowsCloudFilesSyncRootConnectionCoordinatorTests
    {
        private string _tempDirectory = null!;
        private SqliteSyncStateStore _stateStore = null!;

        [SetUp]
        public void SetUp()
        {
            _tempDirectory = Directory.CreateTempSubdirectory("cotton-root-connection-").FullName;
            _stateStore = new SqliteSyncStateStore(Path.Combine(_tempDirectory, "state.db"));
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }

        [Test]
        public async Task StartAsync_ConnectsOnlyEnabledWindowsVirtualFilesPairs()
        {
            SyncPairSettings fullMirror = CreatePair("Full", @"S:\CottonFull", SyncPairMode.FullMirror);
            SyncPairSettings disabledVfs = CreatePair("Disabled", @"S:\CottonDisabled", SyncPairMode.WindowsVirtualFiles, isEnabled: false);
            SyncPairSettings enabledVfs = CreatePair("Virtual", @"S:\CottonVirtual", SyncPairMode.WindowsVirtualFiles);
            FakeSyncPairSettingsStore store = new FakeSyncPairSettingsStore([fullMirror, disabledVfs, enabledVfs]);
            FakeCloudFilesAdapter adapter = new FakeCloudFilesAdapter();
            WindowsCloudFilesSyncRootConnectionCoordinator coordinator = new WindowsCloudFilesSyncRootConnectionCoordinator(
                store,
                adapter,
                new RecordingCallbackHandler(),
                _stateStore);

            await coordinator.StartAsync();

            Assert.Multiple(() =>
            {
                Assert.That(store.InitializeCallCount, Is.EqualTo(1));
                Assert.That(adapter.ConnectedPairs.Select(static pair => pair.Id), Is.EqualTo(new[] { enabledVfs.Id }));
                Assert.That(adapter.ConnectedHandlers, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task StopAsync_DisconnectsConnectedRoots()
        {
            SyncPairSettings first = CreatePair("First", @"S:\CottonFirst", SyncPairMode.WindowsVirtualFiles);
            SyncPairSettings second = CreatePair("Second", @"S:\CottonSecond", SyncPairMode.WindowsVirtualFiles);
            FakeCloudFilesAdapter adapter = new FakeCloudFilesAdapter();
            WindowsCloudFilesSyncRootConnectionCoordinator coordinator = new WindowsCloudFilesSyncRootConnectionCoordinator(
                new FakeSyncPairSettingsStore([first, second]),
                adapter,
                new RecordingCallbackHandler(),
                _stateStore);
            await coordinator.StartAsync();

            await coordinator.StopAsync();
            await coordinator.StopAsync();

            Assert.That(adapter.DisconnectedKeys, Is.EquivalentTo(new[]
            {
                new WindowsCloudFilesConnectionKey(1),
                new WindowsCloudFilesConnectionKey(2),
            }));
        }

        [Test]
        public void StartAsync_StopsBeforeConnectingRootsWhenCanceled()
        {
            SyncPairSettings syncPair = CreatePair("Virtual", @"S:\CottonVirtual", SyncPairMode.WindowsVirtualFiles);
            FakeCloudFilesAdapter adapter = new FakeCloudFilesAdapter();
            WindowsCloudFilesSyncRootConnectionCoordinator coordinator = new WindowsCloudFilesSyncRootConnectionCoordinator(
                new FakeSyncPairSettingsStore([syncPair]),
                adapter,
                new RecordingCallbackHandler(),
                _stateStore);
            using CancellationTokenSource cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            Assert.That(
                async () => await coordinator.StartAsync(cancellation.Token),
                Throws.InstanceOf<OperationCanceledException>());

            Assert.That(adapter.ConnectedPairs, Is.Empty);
        }

        [Test]
        public async Task StartAsync_FolderThatFailsToConnectDoesNotStopOtherFolders()
        {
            SyncPairSettings broken = CreatePair("Broken", @"S:\CottonBroken", SyncPairMode.WindowsVirtualFiles);
            SyncPairSettings working = CreatePair("Working", @"S:\CottonWorking", SyncPairMode.WindowsVirtualFiles);
            FakeCloudFilesAdapter adapter = new() { FailingPairId = broken.Id };
            WindowsCloudFilesSyncRootConnectionCoordinator coordinator = new(
                new FakeSyncPairSettingsStore([broken, working]),
                adapter,
                new RecordingCallbackHandler(),
                _stateStore);
            RecordingSyncPairWork inner = new();
            WindowsCloudFilesConnectedPairWork work = new(inner, coordinator);

            await coordinator.StartAsync();
            await work.RunOnceAsync(working);
            InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(() => work.RunOnceAsync(broken));
            Guid[] synchronizedBeforeRecovery = [.. inner.SyncPairs];
            adapter.FailingPairId = null;
            await work.RunOnceAsync(broken);
            await work.RunOnceAsync(broken);

            Assert.Multiple(() =>
            {
                Assert.That(error?.Message, Is.EqualTo("Connect failed."));
                Assert.That(synchronizedBeforeRecovery, Is.EqualTo(new[] { working.Id }));
                Assert.That(inner.SyncPairs, Is.EqualTo(new[] { working.Id, broken.Id, broken.Id }));
                Assert.That(
                    adapter.ConnectedPairs.Select(static pair => pair.Id),
                    Is.EqualTo(new[] { broken.Id, working.Id, broken.Id, broken.Id }));
            });
        }

        [Test]
        public async Task StartAsync_ConnectsOtherRootsWhenOneFolderIsMissing()
        {
            SyncPairSettings missing = CreatePair("Missing", @"S:\CottonMissing", SyncPairMode.WindowsVirtualFiles);
            SyncPairSettings available = CreatePair("Available", @"S:\CottonAvailable", SyncPairMode.WindowsVirtualFiles);
            FakeCloudFilesAdapter adapter = new()
            {
                ThrowOnConnectionNumber = 1,
                ConnectException = new DirectoryNotFoundException("Local sync root was not found."),
            };
            WindowsCloudFilesSyncRootConnectionCoordinator coordinator = new(
                new FakeSyncPairSettingsStore([missing, available]),
                adapter,
                new RecordingCallbackHandler(),
                _stateStore);

            await coordinator.StartAsync();
            await coordinator.StopAsync();

            Assert.Multiple(() =>
            {
                Assert.That(adapter.ConnectedPairs.Select(static pair => pair.Id), Is.EqualTo(new[] { missing.Id, available.Id }));
                Assert.That(adapter.DisconnectedKeys, Has.Count.EqualTo(1));
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task StartAsync_ReplacedLocalFolderRequiresFullReconcile(bool isRegistered)
        {
            SyncPairSettings syncPair = CreatePair("Virtual", _tempDirectory, SyncPairMode.WindowsVirtualFiles);
            string syncPairId = syncPair.Id.ToString("D");
            await _stateStore.InitializeAsync();
            await _stateStore.SaveChangeCursorAsync(new SyncChangeCursor
            {
                SyncPairId = syncPairId,
                LastCursor = 42,
                HasCompletedFullReconcile = true,
            });
            FakeCloudFilesAdapter adapter = new() { IsRegistered = isRegistered };
            WindowsCloudFilesSyncRootConnectionCoordinator coordinator = new(
                new FakeSyncPairSettingsStore([syncPair]),
                adapter,
                new RecordingCallbackHandler(),
                _stateStore);

            await coordinator.StartAsync();

            SyncChangeCursor cursor = await _stateStore.GetChangeCursorAsync(syncPairId);
            Assert.Multiple(() =>
            {
                Assert.That(cursor.HasCompletedFullReconcile, Is.EqualTo(isRegistered));
                Assert.That(cursor.LastCursor, Is.EqualTo(42));
                Assert.That(adapter.ConnectedPairs, Has.Count.EqualTo(1));
            });
        }

        private static SyncPairSettings CreatePair(
            string name,
            string localRootPath,
            SyncPairMode mode,
            bool isEnabled = true)
        {
            return new SyncPairSettings
            {
                Id = Guid.NewGuid(),
                DisplayName = name,
                LocalRootPath = localRootPath,
                RemoteRootNodeId = Guid.NewGuid(),
                RemoteDisplayPath = "/" + name,
                IsEnabled = isEnabled,
                Mode = mode,
                CreatedAtUtc = new DateTime(2026, 06, 16, 10, 00, 00, DateTimeKind.Utc),
                UpdatedAtUtc = new DateTime(2026, 06, 16, 10, 00, 00, DateTimeKind.Utc),
            };
        }

        private class FakeSyncPairSettingsStore(IReadOnlyList<SyncPairSettings> syncPairs) : ISyncPairSettingsStore
        {
            private readonly IReadOnlyList<SyncPairSettings> _syncPairs = syncPairs;

            public int InitializeCallCount { get; private set; }

            public Task InitializeAsync(CancellationToken cancellationToken = default)
            {
                InitializeCallCount++;
                return Task.CompletedTask;
            }

            public Task<IReadOnlyList<SyncPairSettings>> ListAsync(CancellationToken cancellationToken = default)
            {
                return Task.FromResult(_syncPairs);
            }

            public Task<SyncPairSettings?> GetAsync(Guid syncPairId, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(_syncPairs.FirstOrDefault(pair => pair.Id == syncPairId));
            }

            public Task UpsertAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task DeleteAsync(Guid syncPairId, CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }
        }

        private class RecordingSyncPairWork : ISyncPairWork
        {
            public List<Guid> SyncPairs { get; } = [];

            public Task RunOnceAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
            {
                return RunOnceAsync(syncPair, SyncRunRequest.Full, cancellationToken);
            }

            public Task RunOnceAsync(SyncPairSettings syncPair, SyncRunRequest request, CancellationToken cancellationToken = default)
            {
                SyncPairs.Add(syncPair.Id);
                return Task.CompletedTask;
            }
        }

        private class FakeCloudFilesAdapter : IWindowsCloudFilesAdapter
        {
            private long _nextConnectionKey = 1;

            public List<SyncPairSettings> ConnectedPairs { get; } = [];

            public List<IWindowsCloudFilesCallbackHandler> ConnectedHandlers { get; } = [];

            public List<WindowsCloudFilesConnectionKey> DisconnectedKeys { get; } = [];

            public int? ThrowOnConnectionNumber { get; init; }

            public Exception? ConnectException { get; init; }

            public Guid? FailingPairId { get; set; }

            public bool IsRegistered { get; init; }

            public bool IsSyncRootRegistered(SyncPairSettings syncPair)
            {
                return IsRegistered;
            }

            public RemoteFilePlaceholderResult CreateFilePlaceholder(RemoteFilePlaceholderRequest request)
            {
                throw new NotSupportedException();
            }

            public void UnregisterSyncRoot(SyncPairSettings syncPair)
            {
                throw new NotSupportedException();
            }

            public void DehydratePlaceholder(SyncPairSettings syncPair, string relativePath)
            {
                throw new NotSupportedException();
            }

            public void SetInSyncState(SyncPairSettings syncPair, string relativePath, bool inSync = true)
            {
                throw new NotSupportedException();
            }

            public WindowsCloudFilesConnection ConnectSyncRoot(
                SyncPairSettings syncPair,
                IWindowsCloudFilesCallbackHandler callbackHandler)
            {
                ConnectedPairs.Add(syncPair);
                ConnectedHandlers.Add(callbackHandler);
                if (FailingPairId == syncPair.Id || ThrowOnConnectionNumber == ConnectedPairs.Count)
                {
                    throw ConnectException ?? new InvalidOperationException("Connect failed.");
                }

                WindowsCloudFilesConnectionKey key = new WindowsCloudFilesConnectionKey(_nextConnectionKey++);
                return new WindowsCloudFilesConnection(syncPair.LocalRootPath, key, DisconnectedKeys.Add);
            }

            public void TransferData(WindowsCloudFilesTransferData transfer)
            {
                throw new NotSupportedException();
            }
        }

        private class RecordingCallbackHandler : IWindowsCloudFilesCallbackHandler
        {
            public Task HandleFetchDataAsync(
                WindowsCloudFilesFetchDataRequest request,
                CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public void CancelFetchData(WindowsCloudFilesCancelFetchDataRequest request)
            {
            }

            public Task HandleDehydrateAsync(
                WindowsCloudFilesDehydrateRequest request,
                CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public void NotifyDehydrateCompleted(WindowsCloudFilesDehydrateCompletionNotification notification)
            {
            }
        }
    }
}
