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
        public async Task RunOnceAsync_ObservedDirectoryRenameStateReplacementFailureKeepsSourceBaseline()
        {
            const string sourcePath = "New folder";
            const string targetPath = "Reports";
            RemoteDirectorySnapshot original = RemoteDirectory(sourcePath);
            RemoteTreeSnapshot remoteTree = EmptyRemoteTree();
            remoteTree.Directories.Add(original);
            FakeLocalFileScanner scanner = new()
            {
                Directories = { LocalDirectory(targetPath) },
            };
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            remoteDirectories.ExistingDirectories.Add(original.Node);
            SqliteSyncStateStore durableStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(durableStore, sourcePath, original.Node);
            SyncEngine engine = new(
                scanner,
                new FakeRemoteTreeCrawler(remoteTree),
                new FakeRemoteFileSynchronizer(),
                new FailingReplacePairStateStore(durableStore),
                remoteDirectories: remoteDirectories);

            SyncRunOptions options = new()
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [sourcePath, targetPath],
                    [],
                    [new LocalPathRename(sourcePath, targetPath)]),
            };

            Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunOnceAsync(Pair(), options));

            SyncStateEntry? sourceState = await durableStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? targetState = await durableStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteDirectories.Renames, Has.Count.EqualTo(1));
                Assert.That(sourceState, Is.Not.Null);
                Assert.That(targetState, Is.Null);
            });
        }

        [Test]
        public async Task RunOnceAsync_ObservedDirectoryRenameStateFailureRecoversTrackedSubtreeOnRestart()
        {
            const string sourcePath = "Original";
            const string targetPath = "Renamed";
            const string sourceFilePath = sourcePath + "/book.txt";
            const string targetFilePath = targetPath + "/book.txt";
            const string content = "recovery content";
            WriteFile(targetFilePath, content);
            LocalFileSnapshot targetFile = LocalFile(targetFilePath, content);
            RemoteDirectorySnapshot original = RemoteDirectory(sourcePath);
            NodeFileManifestDto remoteFile = RemoteFile(sourceFilePath, targetFile.ContentHash, sizeBytes: targetFile.SizeBytes);
            remoteFile.NodeId = original.Node.Id;
            RemoteTreeSnapshot initialTree = RemoteTree(remoteFile);
            initialTree.Directories.Add(original);
            FakeLocalFileScanner scanner = new(targetFile)
            {
                Directories = { LocalDirectory(targetPath) },
            };
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            remoteDirectories.ExistingDirectories.Add(original.Node);
            SqliteSyncStateStore durableStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(durableStore, sourcePath, original.Node);
            await InsertBaselineAsync(durableStore, sourceFilePath, targetFile.ContentHash, remoteFile, targetFile.SizeBytes);
            SyncEngine interruptedRun = new(
                scanner,
                new FakeRemoteTreeCrawler(initialTree),
                new FakeRemoteFileSynchronizer(),
                new FailingReplacePairStateStore(durableStore),
                remoteDirectories: remoteDirectories);

            SyncRunOptions renameOptions = new()
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [sourcePath, targetPath],
                    [],
                    [new LocalPathRename(sourcePath, targetPath)]),
            };
            Assert.ThrowsAsync<InvalidOperationException>(() => interruptedRun.RunOnceAsync(Pair(), renameOptions));

            RemoteDirectorySnapshot renamed = new()
            {
                RelativePath = targetPath,
                Node = new NodeDto
                {
                    Id = original.Node.Id,
                    ParentId = original.Node.ParentId,
                    Name = "Renamed",
                },
            };
            NodeFileManifestDto movedRemoteFile = RemoteFile(targetFilePath, remoteFile.ContentHash, remoteFile.Id, remoteFile.SizeBytes);
            movedRemoteFile.NodeId = renamed.Node.Id;
            RemoteTreeSnapshot renamedTree = RemoteTree(movedRemoteFile);
            renamedTree.Directories.Add(renamed);
            SyncEngine recoveryRun = new(
                scanner,
                new FakeRemoteTreeCrawler(renamedTree),
                new FakeRemoteFileSynchronizer(),
                new SqliteSyncStateStore(_databasePath),
                new NoOpLocalFileSyncWriter(),
                remoteDirectories: new FakeRemoteDirectorySynchronizer());

            SyncRunResult result = await recoveryRun.RunOnceAsync(Pair());

            IReadOnlyList<SyncStateEntry> state = await durableStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(state.Select(entry => entry.RelativePath), Is.EquivalentTo(new[]
                {
                    targetPath,
                    targetFilePath,
                }));
                Assert.That(state.Single(entry => entry.RelativePath == targetPath).RemoteNodeId, Is.EqualTo(original.Node.Id));
                Assert.That(state.Single(entry => entry.RelativePath == targetFilePath).RemoteFileId, Is.EqualTo(remoteFile.Id));
            });
        }

        private class NoOpLocalFileSyncWriter : ILocalFileSyncWriter
        {
            public Task<LocalFileWriteResult> WriteFileAsync(
                string rootPath,
                string relativePath,
                Func<Stream, CancellationToken, Task> writeContentAsync,
                DateTime? lastWriteUtc = null,
                string? expectedLocalContentHash = null,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(new LocalFileWriteResult());
            }

            public Task DeleteFileAsync(
                string rootPath,
                string relativePath,
                LocalFileSnapshot? expectedLocalFile,
                CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task MoveFileAsync(
                string rootPath,
                string sourceRelativePath,
                string targetRelativePath,
                CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task CreateDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task MoveDirectoryAsync(
                string rootPath,
                string sourceRelativePath,
                string targetRelativePath,
                CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task DeleteDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public string CreateConflictRelativePath(string rootPath, string relativePath, DateTime timestampUtc)
            {
                return relativePath + ".conflict";
            }
        }
    }
}
