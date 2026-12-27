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
        public async Task DuplicateDirectoryCoalescer_AdoptsEquivalentRootLevelFolders()
        {
            const string sourcePath = "Cafe";
            const string sourceChildPath = "Cafe/Album";
            const string sourceFilePath = "Cafe/Album/song.bin";
            const string targetPath = "Café";
            const string targetChildPath = "Café/Album";
            const string targetFilePath = "Café/Album/song.bin";
            const string content = "same root-level content";
            WriteFile(sourceFilePath, content);
            WriteFile(targetFilePath, content);

            LocalFileSnapshot sourceFile = LocalFile(sourceFilePath, content);
            LocalFileSnapshot targetFile = LocalFile(targetFilePath, content);
            RemoteDirectorySnapshot sourceDirectory = RemoteDirectory(sourcePath);
            RemoteDirectorySnapshot sourceChild = RemoteDirectory(sourceChildPath, sourceDirectory.Node.Id);
            RemoteDirectorySnapshot targetDirectory = new()
            {
                RelativePath = targetPath,
                Node = new NodeDto
                {
                    Id = sourceDirectory.Node.Id,
                    ParentId = _remoteRootNodeId,
                    Name = "Café",
                },
            };
            RemoteDirectorySnapshot targetChild = new()
            {
                RelativePath = targetChildPath,
                Node = new NodeDto
                {
                    Id = sourceChild.Node.Id,
                    ParentId = targetDirectory.Node.Id,
                    Name = "Album",
                },
            };
            NodeFileManifestDto remoteFile = RemoteFile(
                targetFilePath,
                sourceFile.ContentHash!,
                sizeBytes: sourceFile.SizeBytes);
            remoteFile.NodeId = targetChild.Node.Id;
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
            SyncTreeLookups lookups = new(
                scanner.Directories.ToDictionary(directory => SyncPath.ToKey(directory.RelativePath), StringComparer.OrdinalIgnoreCase),
                new[] { targetDirectory, targetChild }
                    .ToDictionary(directory => SyncPath.ToKey(directory.RelativePath), StringComparer.OrdinalIgnoreCase),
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
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(stateStore, sourcePath, sourceDirectory.Node);
            await InsertDirectoryBaselineAsync(stateStore, sourceChildPath, sourceChild.Node);
            await InsertBaselineAsync(stateStore, sourceFilePath, sourceFile.ContentHash, remoteFile, sourceFile.SizeBytes);
            IReadOnlyList<SyncStateEntry> originalStates = await stateStore.LoadPairAsync("pair-a");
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
            RemoteTreeSnapshot remoteTree = RemoteTree(remoteFile);
            remoteTree.Directories.AddRange([targetDirectory, targetChild]);
            RemoteDirectoryDuplicateCoalescer coalescer = new(
                scanner,
                new FakeRemoteTreeCrawler(remoteTree),
                stateStore,
                new SyncLocalContentHashResolver(scanner, null),
                NullLogger.Instance,
                null);

            await coalescer.CoalesceAsync(context);

            IReadOnlyList<SyncStateEntry> states = await stateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(states.Select(state => state.RelativePath), Is.EquivalentTo(new[]
                {
                    targetPath,
                    targetChildPath,
                    targetFilePath,
                }));
                Assert.That(states.Single(state => state.Kind == SyncEntryKind.Directory
                    && state.RemoteNodeId == sourceDirectory.Node.Id).RelativePath, Is.EqualTo(targetPath));
                Assert.That(states.Single(state => state.Kind == SyncEntryKind.File).RelativePath, Is.EqualTo(targetFilePath));
                Assert.That(context.DirectoryStateByPath.Keys, Does.Not.Contain(SyncPath.ToKey(sourcePath)));
                Assert.That(context.FileStateByPath.Keys, Does.Not.Contain(SyncPath.ToKey(sourceFilePath)));
            });
        }
    }
}
