using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_LocalFileMoveStateReplacementFailureKeepsSourceBaseline()
        {
            const string sourcePath = "Library/source.txt";
            const string targetPath = "Library/target.txt";
            const string content = "moved content";
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText(content));
            LocalFileSnapshot local = LocalFile(targetPath, content);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore durableStore = new(_databasePath);
            await InsertBaselineAsync(durableStore, sourcePath, local.ContentHash, remote, local.SizeBytes);
            FailingReplacePairStateStore failingStore = new(durableStore);
            SyncEngine engine = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                failingStore);

            Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunOnceAsync(Pair()));

            SyncStateEntry? sourceState = await durableStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? targetState = await durableStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(sourceState, Is.Not.Null);
                Assert.That(targetState, Is.Null);
            });
        }

        [Test]
        public async Task RunOnceAsync_OnlineOnlyPlaceholderMoveStateReplacementFailureKeepsSourceBaseline()
        {
            const string sourcePath = "Library/source.bin";
            const string targetPath = "Archive/source.bin";
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText("remote content"), sizeBytes: 1024);
            LocalFileSnapshot local = CloudFilesPlaceholderLocal(targetPath, remote.SizeBytes);
            local.LastWriteUtc = remote.UpdatedAt;
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore durableStore = new(_databasePath);
            await InsertPlaceholderBaselineAsync(durableStore, sourcePath, remote);
            FailingReplacePairStateStore failingStore = new(durableStore);
            SyncEngine engine = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                failingStore,
                remoteFilePlaceholderWriter: new FakeRemoteFilePlaceholderWriter());

            Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { AllowInitialVirtualFilesStreaming = false }));

            SyncStateEntry? sourceState = await durableStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? targetState = await durableStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves, Has.Count.EqualTo(1));
                Assert.That(sourceState, Is.Not.Null);
                Assert.That(targetState, Is.Null);
            });
        }
    }
}
