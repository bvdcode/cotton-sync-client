// SPDX-License-Identifier: MIT
// Copyright (c) 2025-2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public class WindowsCloudFilesInterruptedPairRemovalTests
    {
        private string _tempDirectory = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "cotton-pair-removal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_tempDirectory, "root"));
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }

        [Test]
        public async Task BeforeDeleteAsync_InterruptedRemovalDoesNotReportVanishedPlaceholdersAsLocalDeletes()
        {
            SyncPairSettings syncPair = new()
            {
                Id = Guid.NewGuid(),
                DisplayName = "Documents",
                LocalRootPath = Path.Combine(_tempDirectory, "root"),
                RemoteDisplayPath = "/Documents",
                RemoteRootNodeId = Guid.NewGuid(),
                IsEnabled = true,
                Mode = SyncPairMode.WindowsVirtualFiles,
            };
            string syncPairId = syncPair.Id.ToString("D");
            SqliteSyncStateStore stateStore = new(Path.Combine(_tempDirectory, "state.db"));
            await stateStore.InitializeAsync();
            await stateStore.SaveChangeCursorAsync(new SyncChangeCursor
            {
                SyncPairId = syncPairId,
                LastCursor = 42,
                HasCompletedFullReconcile = true,
            });
            await stateStore.UpsertAsync(new SyncStateEntry
            {
                SyncPairId = syncPairId,
                RelativePath = "online-only.txt",
                Kind = SyncEntryKind.File,
                RemoteFileId = Guid.NewGuid(),
                PlaceholderHydrationState = SyncPlaceholderHydrationState.RemoteOnly,
            });
            LocalOfflineChangeDetector detector = new(new LocalFileScanner(), stateStore);
            WindowsCloudFilesSyncPairDeletionHandler handler = new(
                new TimedOutUnregisterAdapter(),
                syncStateStore: stateStore);

            Assert.ThrowsAsync<TimeoutException>(async () => await handler.BeforeDeleteAsync(syncPair));
            SyncRunRequest? request = await detector.DetectAsync(syncPair);
            SyncChangeCursor cursor = await stateStore.GetChangeCursorAsync(syncPairId);

            Assert.Multiple(() =>
            {
                Assert.That(request, Is.Null);
                Assert.That(cursor.HasCompletedFullReconcile, Is.False);
                Assert.That(cursor.LastCursor, Is.EqualTo(42));
            });
        }

        private class TimedOutUnregisterAdapter : IWindowsCloudFilesAdapter
        {
            public RemoteFilePlaceholderResult CreateFilePlaceholder(RemoteFilePlaceholderRequest request)
            {
                throw new NotSupportedException();
            }

            public void UnregisterSyncRoot(SyncPairSettings syncPair)
            {
                throw new TimeoutException("Windows shell helper timed out.");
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
                throw new NotSupportedException();
            }

            public void TransferData(WindowsCloudFilesTransferData transfer)
            {
                throw new NotSupportedException();
            }
        }
    }
}
