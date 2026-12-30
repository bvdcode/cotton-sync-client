// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;

namespace Cotton.Sync.App.Tests.LocalChanges
{
    public class FileSystemLocalSyncRootDirectoryWatcherTests
    {
        private string _root = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "cotton-local-directory-watcher", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        [Test]
        public async Task StartAsync_PublishesCreatedDirectoryEvents()
        {
            Guid syncPairId = Guid.NewGuid();
            string createdPath = Path.Combine(_root, "created-directory");
            FileSystemLocalSyncRootWatcher watcher = new(syncPairId, _root);
            TaskCompletionSource<LocalSyncRootChange> observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, change) =>
            {
                if (string.Equals(change.FullPath, createdPath, StringComparison.OrdinalIgnoreCase)
                    && change.Kind == LocalSyncRootChangeKind.Created)
                {
                    observed.TrySetResult(change);
                }
            };

            await watcher.StartAsync();
            Directory.CreateDirectory(createdPath);
            string nestedDirectoryPath = Path.Combine(createdPath, "level-one", "level-two");
            Directory.CreateDirectory(nestedDirectoryPath);
            string nestedFilePath = Path.Combine(nestedDirectoryPath, "file.txt");
            string siblingFilePath = Path.Combine(createdPath, "sibling.txt");
            await File.WriteAllTextAsync(nestedFilePath, "nested-content");
            await File.WriteAllTextAsync(siblingFilePath, "sibling-content");

            LocalSyncRootChange localChange = await observed.Task.WaitAsync(TestTimeouts.Completion);
            await watcher.DisposeAsync();

            Assert.Multiple(() =>
            {
                Assert.That(localChange.SyncPairId, Is.EqualTo(syncPairId));
                Assert.That(localChange.FullPath, Is.EqualTo(createdPath));
                Assert.That(localChange.Kind, Is.EqualTo(LocalSyncRootChangeKind.Created));
                Assert.That(File.ReadAllText(nestedFilePath), Is.EqualTo("nested-content"));
                Assert.That(File.ReadAllText(siblingFilePath), Is.EqualTo("sibling-content"));
            });
        }

        [Test]
        public async Task StartAsync_PublishesDeletedDirectoryEvents()
        {
            Guid syncPairId = Guid.NewGuid();
            string deletedPath = Path.Combine(_root, "deleted-directory");
            Directory.CreateDirectory(deletedPath);
            string nestedDirectoryPath = Path.Combine(deletedPath, "level-one", "level-two");
            Directory.CreateDirectory(nestedDirectoryPath);
            await File.WriteAllTextAsync(Path.Combine(nestedDirectoryPath, "file.txt"), "nested-content");
            await File.WriteAllTextAsync(Path.Combine(deletedPath, "sibling.txt"), "sibling-content");
            FileSystemLocalSyncRootWatcher watcher = new(syncPairId, _root);
            TaskCompletionSource<LocalSyncRootChange> observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, change) =>
            {
                if (string.Equals(change.FullPath, deletedPath, StringComparison.OrdinalIgnoreCase)
                    && change.Kind == LocalSyncRootChangeKind.Deleted)
                {
                    observed.TrySetResult(change);
                }
            };

            await watcher.StartAsync();
            Directory.Delete(deletedPath, recursive: true);

            LocalSyncRootChange localChange = await observed.Task.WaitAsync(TestTimeouts.Completion);
            await watcher.DisposeAsync();

            Assert.Multiple(() =>
            {
                Assert.That(localChange.SyncPairId, Is.EqualTo(syncPairId));
                Assert.That(localChange.FullPath, Is.EqualTo(deletedPath));
                Assert.That(localChange.Kind, Is.EqualTo(LocalSyncRootChangeKind.Deleted));
                Assert.That(Directory.Exists(deletedPath), Is.False);
            });
        }

        [Test]
        public async Task StartAsync_PublishesRenamedDirectoryPaths()
        {
            Guid syncPairId = Guid.NewGuid();
            string oldPath = Path.Combine(_root, "old-directory");
            string newPath = Path.Combine(_root, "new-directory");
            Directory.CreateDirectory(oldPath);
            FileSystemLocalSyncRootWatcher watcher = new(syncPairId, _root);
            TaskCompletionSource<LocalSyncRootChange> observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, change) =>
            {
                if (change.Kind == LocalSyncRootChangeKind.Renamed
                    && string.Equals(change.OldFullPath, oldPath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(change.FullPath, newPath, StringComparison.OrdinalIgnoreCase))
                {
                    observed.TrySetResult(change);
                }
            };

            await watcher.StartAsync();
            Directory.Move(oldPath, newPath);

            LocalSyncRootChange localChange = await observed.Task.WaitAsync(TestTimeouts.Completion);
            await watcher.DisposeAsync();

            Assert.Multiple(() =>
            {
                Assert.That(localChange.SyncPairId, Is.EqualTo(syncPairId));
                Assert.That(localChange.OldFullPath, Is.EqualTo(oldPath));
                Assert.That(localChange.FullPath, Is.EqualTo(newPath));
                Assert.That(localChange.Kind, Is.EqualTo(LocalSyncRootChangeKind.Renamed));
            });
        }

        [Test]
        public async Task StartAsync_PublishesRenamedDirectoryWithNestedMaterializedFile()
        {
            Guid syncPairId = Guid.NewGuid();
            string oldPath = Path.Combine(_root, "old-directory");
            string newPath = Path.Combine(_root, "new-directory");
            string nestedFilePath = Path.Combine(oldPath, "level-one", "level-two", "file.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(nestedFilePath)!);
            await File.WriteAllTextAsync(nestedFilePath, "nested-content");
            string siblingFilePath = Path.Combine(oldPath, "sibling.txt");
            await File.WriteAllTextAsync(siblingFilePath, "sibling-content");
            FileSystemLocalSyncRootWatcher watcher = new(syncPairId, _root);
            TaskCompletionSource<LocalSyncRootChange> observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, change) =>
            {
                if (change.Kind == LocalSyncRootChangeKind.Renamed
                    && string.Equals(change.OldFullPath, oldPath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(change.FullPath, newPath, StringComparison.OrdinalIgnoreCase))
                {
                    observed.TrySetResult(change);
                }
            };

            await watcher.StartAsync();
            Directory.Move(oldPath, newPath);

            LocalSyncRootChange localChange = await observed.Task.WaitAsync(TestTimeouts.Completion);
            await watcher.DisposeAsync();
            string movedNestedFilePath = Path.Combine(newPath, "level-one", "level-two", "file.txt");
            string movedSiblingFilePath = Path.Combine(newPath, "sibling.txt");

            Assert.Multiple(() =>
            {
                Assert.That(localChange.SyncPairId, Is.EqualTo(syncPairId));
                Assert.That(localChange.OldFullPath, Is.EqualTo(oldPath));
                Assert.That(localChange.FullPath, Is.EqualTo(newPath));
                Assert.That(File.ReadAllText(movedNestedFilePath), Is.EqualTo("nested-content"));
                Assert.That(File.ReadAllText(movedSiblingFilePath), Is.EqualTo("sibling-content"));
            });
        }
    }
}
