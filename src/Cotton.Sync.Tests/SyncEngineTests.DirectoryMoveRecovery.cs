using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using System.Text;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_LocalCopyOfTrackedFileUploadsCopyWithoutMovingSource()
        {
            const string sourcePath = "Library/original.txt";
            const string copyPath = "Library/copy.txt";
            const string content = "copied tracked content";

            WriteFile(sourcePath, content);
            WriteFile(copyPath, content);
            LocalFileSnapshot source = LocalFile(sourcePath, content);
            LocalFileSnapshot copy = LocalFile(copyPath, content);
            NodeFileManifestDto remote = RemoteFile(sourcePath, source.ContentHash, sizeBytes: source.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(source, copy),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, sourcePath, source.ContentHash, remote, source.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? sourceState = await stateStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? copyState = await stateStore.GetAsync("pair-a", copyPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { copyPath }));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Uploaded }));
                Assert.That(sourceState, Is.Not.Null);
                Assert.That(sourceState!.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(copyState, Is.Not.Null);
                Assert.That(copyState!.LocalContentHash, Is.EqualTo(copy.ContentHash));
                Assert.That(File.Exists(Path.Combine(_root, sourcePath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
                Assert.That(File.Exists(Path.Combine(_root, copyPath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
            });
        }

        [Test]
        public async Task RunOnceAsync_RestartsAfterRemoteFileMoveBeforeStateUpdate()
        {
            const string sourcePath = "Library/original.txt";
            const string targetPath = "Library/renamed.txt";
            const string content = "file move recovery";
            Guid remoteFileId = Guid.NewGuid();

            WriteFile(targetPath, content);
            LocalFileSnapshot local = LocalFile(targetPath, content);
            NodeFileManifestDto sourceRemote = RemoteFile(sourcePath, local.ContentHash, remoteFileId, local.SizeBytes);
            NodeFileManifestDto targetRemote = RemoteFile(targetPath, local.ContentHash, remoteFileId, local.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore durableStore = new(_databasePath);
            await InsertBaselineAsync(durableStore, sourcePath, local.ContentHash, sourceRemote, local.SizeBytes);

            SyncEngine interruptedRun = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(sourceRemote)),
                remoteFiles,
                new FailingReplacePairStateStore(durableStore));

            Assert.ThrowsAsync<InvalidOperationException>(() => interruptedRun.RunOnceAsync(Pair()));
            Assert.That(remoteFiles.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { targetPath }));

            SyncEngine recoveryRun = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(targetRemote)),
                remoteFiles,
                new SqliteSyncStateStore(_databasePath));

            SyncRunResult result = await recoveryRun.RunOnceAsync(Pair());
            SyncStateEntry? sourceState = await durableStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? targetState = await durableStore.GetAsync("pair-a", targetPath);

            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(sourceState, Is.Null);
                Assert.That(targetState, Is.Not.Null);
                Assert.That(targetState!.RemoteFileId, Is.EqualTo(remoteFileId));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_RestartsAfterLocalDirectoryMoveBeforeStateUpdate()
        {
            const string sourcePath = "Projects";
            const string sourceChildPath = "Projects/Source";
            const string sourceFilePath = "Projects/Source/data.txt";
            const string targetPath = "Archive/Projects";
            const string targetChildPath = "Archive/Projects/Source";
            const string targetFilePath = "Archive/Projects/Source/data.txt";
            const string content = "directory move recovery";

            WriteFile(sourceFilePath, content);
            Directory.CreateDirectory(Path.Combine(_root, "Archive"));

            RemoteDirectorySnapshot source = RemoteDirectory(sourcePath);
            RemoteDirectorySnapshot sourceChild = RemoteDirectory(sourceChildPath, source.Node.Id);
            RemoteDirectorySnapshot targetParent = RemoteDirectory("Archive");
            RemoteDirectorySnapshot moved = new()
            {
                RelativePath = targetPath,
                Node = new NodeDto
                {
                    Id = source.Node.Id,
                    ParentId = targetParent.Node.Id,
                    Name = "Projects",
                },
            };
            RemoteDirectorySnapshot movedChild = new()
            {
                RelativePath = targetChildPath,
                Node = new NodeDto
                {
                    Id = sourceChild.Node.Id,
                    ParentId = moved.Node.Id,
                    Name = "Source",
                },
            };
            NodeFileManifestDto oldRemoteFile = RemoteFile(sourceFilePath, HashText(content));
            oldRemoteFile.NodeId = sourceChild.Node.Id;
            NodeFileManifestDto movedRemoteFile = RemoteFile(targetFilePath, oldRemoteFile.ContentHash, oldRemoteFile.Id);
            movedRemoteFile.NodeId = movedChild.Node.Id;

            RemoteTreeSnapshot movedTree = EmptyRemoteTree();
            movedTree.Directories.AddRange([targetParent, moved, movedChild]);
            movedTree.Files.Add(new RemoteFileSnapshot { RelativePath = targetFilePath, File = movedRemoteFile });

            SqliteSyncStateStore durableStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(durableStore, sourcePath, source.Node);
            await InsertDirectoryBaselineAsync(durableStore, sourceChildPath, sourceChild.Node);
            await InsertBaselineAsync(durableStore, sourceFilePath, oldRemoteFile.ContentHash!, oldRemoteFile, Encoding.UTF8.GetByteCount(content));

            SyncEngine interruptedRun = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(movedTree),
                new FakeRemoteFileSynchronizer(),
                durableStore,
                new ThrowAfterDirectoryMoveWriter());

            Assert.ThrowsAsync<InvalidOperationException>(() => interruptedRun.RunOnceAsync(Pair()));
            Assert.That(File.Exists(Path.Combine(_root, targetFilePath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_root, sourcePath)), Is.False);
            Assert.That(
                (await durableStore.LoadPairAsync("pair-a")).Select(entry => entry.RelativePath),
                Is.EqualTo(new[] { sourcePath, sourceChildPath, sourceFilePath }));

            SyncEngine recoveryRun = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(movedTree),
                new FakeRemoteFileSynchronizer(),
                new SqliteSyncStateStore(_databasePath));

            SyncRunResult result = await recoveryRun.RunOnceAsync(Pair());
            IReadOnlyList<SyncStateEntry> state = await durableStore.LoadPairAsync("pair-a");

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, targetFilePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo(content));
                Assert.That(Directory.Exists(Path.Combine(_root, sourcePath)), Is.False);
                Assert.That(state.Select(entry => entry.RelativePath), Is.EqualTo(new[] { "Archive", targetPath, targetChildPath, targetFilePath }));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_RestartsAfterPartialDirectoryMoveStateUpdate()
        {
            const string sourcePath = "Projects";
            const string sourceChildPath = "Projects/Source";
            const string sourceFilePath = "Projects/Source/data.txt";
            const string targetPath = "Archive/Projects";
            const string targetChildPath = "Archive/Projects/Source";
            const string targetFilePath = "Archive/Projects/Source/data.txt";
            const string content = "partial directory move recovery";

            WriteFile(sourceFilePath, content);
            Directory.CreateDirectory(Path.Combine(_root, "Archive"));

            RemoteDirectorySnapshot source = RemoteDirectory(sourcePath);
            RemoteDirectorySnapshot sourceChild = RemoteDirectory(sourceChildPath, source.Node.Id);
            RemoteDirectorySnapshot targetParent = RemoteDirectory("Archive");
            RemoteDirectorySnapshot moved = new()
            {
                RelativePath = targetPath,
                Node = new NodeDto
                {
                    Id = source.Node.Id,
                    ParentId = targetParent.Node.Id,
                    Name = "Projects",
                },
            };
            RemoteDirectorySnapshot movedChild = new()
            {
                RelativePath = targetChildPath,
                Node = new NodeDto
                {
                    Id = sourceChild.Node.Id,
                    ParentId = moved.Node.Id,
                    Name = "Source",
                },
            };
            NodeFileManifestDto oldRemoteFile = RemoteFile(sourceFilePath, HashText(content));
            oldRemoteFile.NodeId = sourceChild.Node.Id;
            NodeFileManifestDto movedRemoteFile = RemoteFile(targetFilePath, oldRemoteFile.ContentHash, oldRemoteFile.Id);
            movedRemoteFile.NodeId = movedChild.Node.Id;
            RemoteTreeSnapshot movedTree = EmptyRemoteTree();
            movedTree.Directories.AddRange([targetParent, moved, movedChild]);
            movedTree.Files.Add(new RemoteFileSnapshot { RelativePath = targetFilePath, File = movedRemoteFile });

            SqliteSyncStateStore durableStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(durableStore, sourcePath, source.Node);
            await InsertDirectoryBaselineAsync(durableStore, sourceChildPath, sourceChild.Node);
            await InsertBaselineAsync(durableStore, sourceFilePath, oldRemoteFile.ContentHash!, oldRemoteFile, Encoding.UTF8.GetByteCount(content));

            SyncEngine interruptedRun = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(movedTree),
                new FakeRemoteFileSynchronizer(),
                new FailingReplacePairStateStore(durableStore));

            Assert.ThrowsAsync<InvalidOperationException>(() => interruptedRun.RunOnceAsync(Pair()));
            Assert.That(File.Exists(Path.Combine(_root, targetFilePath.Replace('/', Path.DirectorySeparatorChar))), Is.True);

            SyncEngine recoveryRun = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(movedTree),
                new FakeRemoteFileSynchronizer(),
                new SqliteSyncStateStore(_databasePath));

            SyncRunResult result = await recoveryRun.RunOnceAsync(Pair());
            IReadOnlyList<SyncStateEntry> state = await durableStore.LoadPairAsync("pair-a");

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, targetFilePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo(content));
                Assert.That(Directory.Exists(Path.Combine(_root, sourcePath)), Is.False);
                Assert.That(state.Select(entry => entry.RelativePath), Is.EqualTo(new[] { "Archive", targetPath, targetChildPath, targetFilePath }));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        private class ThrowAfterDirectoryMoveWriter : ILocalFileSyncWriter
        {
            private readonly AtomicLocalFileSyncWriter _inner = new();

            public Task<LocalFileWriteResult> WriteFileAsync(
                string rootPath,
                string relativePath,
                Func<Stream, CancellationToken, Task> writeContentAsync,
                DateTime? lastWriteUtc = null,
                string? expectedLocalContentHash = null,
                CancellationToken cancellationToken = default)
            {
                return _inner.WriteFileAsync(rootPath, relativePath, writeContentAsync, lastWriteUtc, expectedLocalContentHash, cancellationToken);
            }

            public Task DeleteFileAsync(
                string rootPath,
                string relativePath,
                LocalFileSnapshot? expectedLocalFile,
                CancellationToken cancellationToken = default)
            {
                return _inner.DeleteFileAsync(rootPath, relativePath, expectedLocalFile, cancellationToken);
            }

            public Task MoveFileAsync(
                string rootPath,
                string sourceRelativePath,
                string targetRelativePath,
                CancellationToken cancellationToken = default)
            {
                return _inner.MoveFileAsync(rootPath, sourceRelativePath, targetRelativePath, cancellationToken);
            }

            public Task CreateDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
            {
                return _inner.CreateDirectoryAsync(rootPath, relativePath, cancellationToken);
            }

            public async Task MoveDirectoryAsync(
                string rootPath,
                string sourceRelativePath,
                string targetRelativePath,
                CancellationToken cancellationToken = default)
            {
                await _inner.MoveDirectoryAsync(rootPath, sourceRelativePath, targetRelativePath, cancellationToken);
                throw new InvalidOperationException("Simulated interruption after the local directory move.");
            }

            public Task DeleteDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
            {
                return _inner.DeleteDirectoryAsync(rootPath, relativePath, cancellationToken);
            }

            public string CreateConflictRelativePath(string rootPath, string relativePath, DateTime timestampUtc)
            {
                return _inner.CreateConflictRelativePath(rootPath, relativePath, timestampUtc);
            }
        }

    }
}
