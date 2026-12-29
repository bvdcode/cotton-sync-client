using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WhenCompleteLocalScanFails_DoesNotDeleteRemoteBaseline()
        {
            const string relativePath = "Books/book.epub";
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("baseline"));
            LocalFileUnavailableException failure = new(
                relativePath,
                Path.Combine(_root, relativePath),
                "the local provider returned a transient I/O error.");
            FailingLocalFileScanner scanner = new(failure);
            FakeRemoteTreeCrawler crawler = new(RemoteTree(remote));
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(scanner, crawler, remoteFiles, stateStore);
            await InsertBaselineAsync(stateStore, relativePath, remote.ContentHash, remote);

            LocalFileUnavailableException? exception = Assert.ThrowsAsync<LocalFileUnavailableException>(
                () => engine.RunOnceAsync(Pair()));
            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(exception, Is.SameAs(failure));
                Assert.That(crawler.CrawlCalls, Is.Zero);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(entry, Is.Not.Null);
                Assert.That(entry!.RemoteFileId, Is.EqualTo(remote.Id));
            });
        }

        [Test]
        public async Task RunOnceAsync_WhenLocalDirectoryPermissionIsDenied_DoesNotDeleteRemoteBaseline()
        {
            const string relativePath = "Books/book.epub";
            LocalFilePermissionDeniedException failure = new(
                "Books",
                Path.Combine(_root, "Books"),
                "the local directory is not readable.");
            FailingLocalFileScanner scanner = new(failure);
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("baseline"));
            FakeRemoteTreeCrawler crawler = new(RemoteTree(remote));
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(scanner, crawler, remoteFiles, stateStore);
            await InsertBaselineAsync(stateStore, relativePath, remote.ContentHash, remote);

            LocalFilePermissionDeniedException? exception = Assert.ThrowsAsync<LocalFilePermissionDeniedException>(
                () => engine.RunOnceAsync(Pair()));
            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);

            Assert.Multiple(() =>
            {
                Assert.That(exception, Is.SameAs(failure));
                Assert.That(crawler.CrawlCalls, Is.Zero);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(entry, Is.Not.Null);
                Assert.That(entry!.RemoteFileId, Is.EqualTo(remote.Id));
            });
        }

        private class FailingLocalFileScanner(Exception failure) : ILocalFileScanner
        {
            public Task<IReadOnlyList<LocalFileSnapshot>> ScanAsync(
                string rootPath,
                CancellationToken cancellationToken = default)
            {
                return Task.FromException<IReadOnlyList<LocalFileSnapshot>>(failure);
            }
        }
    }
}
