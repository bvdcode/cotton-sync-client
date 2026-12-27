using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests.Remote
{
    public partial class RemoteTreeCrawlerTests
    {
        [TestCase("CON")]
        [TestCase("report?.txt")]
        [TestCase("trailing.")]
        public void CrawlAsync_RejectsWindowsInvalidRemoteNames(string name)
        {
            Guid rootId = Guid.NewGuid();
            FakeNodeClient client = new FakeNodeClient();
            client.Nodes[rootId] = Node(rootId, null, "root");
            client.Children[(rootId, 1)] = new FakeNodePage
            {
                TotalCount = 1,
                Files = [File(rootId, name)],
            };
            RemoteTreeCrawler crawler = new RemoteTreeCrawler(client);

            SyncPathValidationException? exception = Assert.ThrowsAsync<SyncPathValidationException>(
                () => crawler.CrawlAsync(rootId));

            Assert.Multiple(() =>
            {
                Assert.That(exception, Is.Not.Null);
                Assert.That(exception!.RelativePath, Is.EqualTo(name));
                Assert.That(exception.Segment, Is.EqualTo(name));
            });
        }

        [Test]
        public void CrawlStreamingAsync_RejectsWindowsInvalidRemoteNamesBeforeEmittingThem()
        {
            Guid rootId = Guid.NewGuid();
            FakeNodeClient client = new FakeNodeClient();
            client.Nodes[rootId] = Node(rootId, null, "root");
            client.Children[(rootId, 1)] = new FakeNodePage
            {
                TotalCount = 1,
                Files = [File(rootId, "NUL.txt")],
            };
            RemoteTreeCrawler crawler = new RemoteTreeCrawler(client);
            RecordingStreamSink sink = new RecordingStreamSink();

            SyncPathValidationException? exception = Assert.ThrowsAsync<SyncPathValidationException>(
                () => crawler.CrawlStreamingAsync(rootId, sink, progress: null));

            Assert.Multiple(() =>
            {
                Assert.That(exception, Is.Not.Null);
                Assert.That(exception!.RelativePath, Is.EqualTo("NUL.txt"));
                Assert.That(sink.Files, Is.Empty);
                Assert.That(sink.Directories, Is.Empty);
            });
        }
    }
}
