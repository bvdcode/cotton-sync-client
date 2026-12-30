// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Remote;

namespace Cotton.Sync.Tests.Remote
{
    public partial class RemoteTreeCrawlerTests
    {
        [TestCase("snapshot")]
        [TestCase("lookups")]
        [TestCase("stream")]
        public async Task FullCrawl_ReadsIndependentDirectoriesConcurrently(string mode)
        {
            Guid rootId = Guid.NewGuid();
            FakeNodeClient client = CreateWideTree(rootId, directoryCount: 40);
            client.GetChildrenDelay = TimeSpan.FromMilliseconds(20);

            await ReadDisappearingDirectoryAsync(new RemoteTreeCrawler(client), rootId, mode, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(client.MaxConcurrentGetChildrenCalls, Is.InRange(2, 8));
                Assert.That(client.GetChildrenCalls, Has.Count.EqualTo(41));
                Assert.That(client.GetChildrenCalls, Is.Unique);
            });
        }

        [Test]
        public async Task CrawlLookupsAsync_ConcurrentReadsKeepEveryEntryAndMonotonicProgress()
        {
            Guid rootId = Guid.NewGuid();
            FakeNodeClient client = CreateWideTree(rootId, directoryCount: 300);
            client.GetChildrenDelay = TimeSpan.FromMilliseconds(1);
            RecordingProgress<RemoteTreeScanProgress> progress = new();

            RemoteTreeLookupSnapshot snapshot = await new RemoteTreeCrawler(client).CrawlLookupsAsync(rootId, progress);

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.DirectoriesByPath, Has.Count.EqualTo(300));
                Assert.That(snapshot.FilesByPath, Has.Count.EqualTo(300));
                Assert.That(progress.Values.Select(item => item.FilesScanned), Is.Ordered);
                Assert.That(progress.Values.Select(item => item.DirectoriesScanned), Is.Ordered);
                Assert.That(progress.Values[^1].EntriesExpected, Is.EqualTo(600));
            });
        }

        [Test]
        public void CrawlLookupsAsync_FirstFailureStopsRemainingReadsAndIsReported()
        {
            Guid rootId = Guid.NewGuid();
            FakeNodeClient client = CreateWideTree(rootId, directoryCount: 500);
            client.GetChildrenDelay = TimeSpan.FromMilliseconds(5);
            HttpRequestException original = new("Connection reset.");
            client.ChildrenFailures[(client.Children[(rootId, 1)].Nodes.First().Id, 1)] = original;

            HttpRequestException? failure = Assert.ThrowsAsync<HttpRequestException>(
                () => new RemoteTreeCrawler(client).CrawlLookupsAsync(rootId, null));

            Assert.Multiple(() =>
            {
                Assert.That(failure, Is.SameAs(original));
                Assert.That(client.GetChildrenCalls, Has.Count.LessThan(100));
            });
        }

        [Test]
        public void CrawlLookupsAsync_CancellationStopsConcurrentReads()
        {
            Guid rootId = Guid.NewGuid();
            FakeNodeClient client = CreateWideTree(rootId, directoryCount: 10);
            client.GetChildrenDelay = Timeout.InfiniteTimeSpan;
            using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(50));

            OperationCanceledException? failure = Assert.CatchAsync<OperationCanceledException>(
                () => new RemoteTreeCrawler(client).CrawlLookupsAsync(rootId, null, cancellation.Token));

            Assert.That(failure!.CancellationToken, Is.EqualTo(cancellation.Token));
        }

        private static FakeNodeClient CreateWideTree(Guid rootId, int directoryCount)
        {
            FakeNodeClient client = new();
            client.Nodes[rootId] = Node(rootId, null, "root");
            FakeNodePage rootPage = new() { TotalCount = directoryCount };
            for (int index = 0; index < directoryCount; index++)
            {
                Guid directoryId = Guid.NewGuid();
                client.Nodes[directoryId] = Node(directoryId, rootId, $"Folder {index}");
                rootPage.Nodes = [.. rootPage.Nodes, client.Nodes[directoryId]];
                client.Children[(directoryId, 1)] = new FakeNodePage
                {
                    TotalCount = 1,
                    Files = [File(directoryId, "file.txt")],
                };
            }

            client.Children[(rootId, 1)] = rootPage;
            return client;
        }
    }
}
