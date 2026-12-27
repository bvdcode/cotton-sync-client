using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task DuplicateDirectoryCoalescer_StateWriteFailureKeepsSourceBaselineForRecovery()
        {
            const string sourcePath = "Music/Cafe";
            const string sourceChildPath = "Music/Cafe/Album";
            const string sourceFilePath = "Music/Cafe/Album/song.bin";
            const string targetPath = "Music/Café";
            const string targetChildPath = "Music/Café/Album";
            const string targetFilePath = "Music/Café/Album/song.bin";
            const string content = "same music content";
            WriteFile(sourceFilePath, content);
            WriteFile(targetFilePath, content);
            LocalFileSnapshot sourceFile = LocalFile(sourceFilePath, content);
            LocalFileSnapshot targetFile = LocalFile(targetFilePath, content);
            RemoteDirectorySnapshot originalDirectory = RemoteDirectory(sourcePath);
            RemoteDirectorySnapshot originalChild = RemoteDirectory(sourceChildPath, originalDirectory.Node.Id);
            RemoteDirectorySnapshot remoteDirectory = new()
            {
                RelativePath = targetPath,
                Node = new NodeDto
                {
                    Id = originalDirectory.Node.Id,
                    ParentId = originalDirectory.Node.ParentId,
                    Name = "Café",
                },
            };
            RemoteDirectorySnapshot remoteChild = new()
            {
                RelativePath = targetChildPath,
                Node = new NodeDto
                {
                    Id = originalChild.Node.Id,
                    ParentId = remoteDirectory.Node.Id,
                    Name = "Album",
                },
            };
            NodeFileManifestDto remoteFile = RemoteFile(targetFilePath, sourceFile.ContentHash, sizeBytes: sourceFile.SizeBytes);
            remoteFile.NodeId = remoteChild.Node.Id;
            FakeLocalFileScanner scanner = new(sourceFile, targetFile)
            {
                Directories =
                {
                    LocalDirectory(sourcePath),
                    LocalDirectory(sourceChildPath),
                    LocalDirectory(targetPath),
                    LocalDirectory(targetChildPath),
                },
            };
            SqliteSyncStateStore durableStore = new(_databasePath);
            await durableStore.InitializeAsync();
            await InsertDirectoryBaselineAsync(durableStore, sourcePath, originalDirectory.Node);
            await InsertDirectoryBaselineAsync(durableStore, sourceChildPath, originalChild.Node);
            await InsertBaselineAsync(durableStore, sourceFilePath, sourceFile.ContentHash, remoteFile, sourceFile.SizeBytes);
            RemoteTreeSnapshot remoteTree = RemoteTree(remoteFile);
            remoteTree.Directories.AddRange([remoteDirectory, remoteChild]);
            SyncTreeLookups lookups = new(
                scanner.Directories.ToDictionary(directory => SyncPath.ToKey(directory.RelativePath), StringComparer.OrdinalIgnoreCase),
                new[] { remoteDirectory, remoteChild }.ToDictionary(directory => SyncPath.ToKey(directory.RelativePath), StringComparer.OrdinalIgnoreCase),
                scanner.Files.ToDictionary(file => SyncPath.ToKey(file.RelativePath), StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, RemoteFileSnapshot>(StringComparer.OrdinalIgnoreCase)
                {
                    [SyncPath.ToKey(targetFilePath)] = new RemoteFileSnapshot
                    {
                        RelativePath = targetFilePath,
                        File = remoteFile,
                    },
                },
                new NodeDto { Id = _remoteRootNodeId });
            IReadOnlyList<SyncStateEntry> originalStates = await durableStore.LoadPairAsync("pair-a");
            SyncRunContext context = new(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions(),
                new SyncRunResult(),
                lookups,
                originalStates.Where(state => state.Kind == SyncEntryKind.Directory)
                    .ToDictionary(state => SyncPath.ToKey(state.RelativePath), StringComparer.OrdinalIgnoreCase),
                originalStates.Where(state => state.Kind == SyncEntryKind.File)
                    .ToDictionary(state => SyncPath.ToKey(state.RelativePath), StringComparer.OrdinalIgnoreCase),
                null,
                DateTime.UtcNow,
                CancellationToken.None);
            FailingReplacePairStateStore failingStore = new(durableStore);
            RemoteDirectoryDuplicateCoalescer coalescer = new(
                scanner,
                new FakeRemoteTreeCrawler(remoteTree),
                failingStore,
                new SyncLocalContentHashResolver(scanner, null),
                NullLogger.Instance,
                null);

            InvalidOperationException? exception = Assert.ThrowsAsync<InvalidOperationException>(
                () => coalescer.CoalesceAsync(context));

            IReadOnlyList<SyncStateEntry> actualStates = await durableStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(exception?.Message, Is.EqualTo("State pair replacement failed."));
                Assert.That(actualStates.Select(state => state.RelativePath),
                    Is.EqualTo(new[] { sourcePath, sourceChildPath, sourceFilePath }));
            });
        }
    }
}
