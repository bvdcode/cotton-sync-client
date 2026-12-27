using System.Net;
using System.Text;
using Cotton.Sdk;
using Cotton.Sdk.Sync;
using Cotton.Sync.Remote;

namespace Cotton.Sync.Tests.Remote
{
    public partial class SdkRemoteFileSynchronizerTests
    {
        [Test]
        public async Task DownloadFileAsync_TruncatedCachedChunk_RedownloadsAndCompletes()
        {
            Guid fileId = Guid.NewGuid();
            byte[] content = Encoding.UTF8.GetBytes("abcdefghijkl");
            FakeCottonCloudClient client = new(chunkSizeBytes: 4);
            client.FilesClient.Downloads[fileId] = content;
            client.FilesClient.DownloadChunkSizeBytes = 4;
            client.FilesClient.InterruptedChunkNumber = 2;
            client.FilesClient.InterruptedChunkFailuresRemaining = 1;
            SdkRemoteFileSynchronizerOptions options = new()
            {
                DownloadCacheDirectory = Path.Combine(_root, "cache"),
                MaxDownloadChunkAttempts = 1,
                MaxConcurrentChunkDownloads = 1,
            };

            await using (MemoryStream interrupted = new())
            {
                Assert.ThrowsAsync<HttpIOException>(async () =>
                    await new SdkRemoteFileSynchronizer(client, options)
                        .DownloadFileAsync(new RemoteFileDownloadIdentity(fileId, content.Length, ETag(content)),
                            "Docs/file.txt", interrupted, null));
            }

            string cachedChunk = Directory.EnumerateFiles(
                options.DownloadCacheDirectory, "00000001.chunk", SearchOption.AllDirectories).Single();
            await File.WriteAllBytesAsync(cachedChunk, Encoding.UTF8.GetBytes("x"));
            await using MemoryStream resumed = new();
            await new SdkRemoteFileSynchronizer(client, options).DownloadFileAsync(
                new RemoteFileDownloadIdentity(fileId, content.Length, ETag(content)),
                "Docs/file.txt", resumed, null);

            Assert.Multiple(() =>
            {
                Assert.That(resumed.ToArray(), Is.EqualTo(content));
                Assert.That(
                    client.FilesClient.ChunkDownloads.Select(item => item.ChunkNumber),
                    Is.EqualTo(new[] { 0, 1, 2, 0, 2, 0, 1, 2 }));
                Assert.That(Directory.EnumerateDirectories(options.DownloadCacheDirectory), Is.Empty);
            });
        }

        [Test]
        public async Task DownloadFileAsync_CorruptedCachedChunkOfSameSize_RedownloadsAndCompletes()
        {
            Guid fileId = Guid.NewGuid();
            byte[] content = Encoding.UTF8.GetBytes("abcdefghijkl");
            FakeCottonCloudClient client = new(chunkSizeBytes: 4);
            client.FilesClient.Downloads[fileId] = content;
            client.FilesClient.DownloadChunkSizeBytes = 4;
            client.FilesClient.InterruptedChunkNumber = 2;
            client.FilesClient.InterruptedChunkFailuresRemaining = 1;
            SdkRemoteFileSynchronizerOptions options = new()
            {
                DownloadCacheDirectory = Path.Combine(_root, "cache"),
                MaxDownloadChunkAttempts = 1,
                MaxConcurrentChunkDownloads = 1,
            };

            await using (MemoryStream interrupted = new())
            {
                Assert.ThrowsAsync<HttpIOException>(async () =>
                    await new SdkRemoteFileSynchronizer(client, options)
                        .DownloadFileAsync(new RemoteFileDownloadIdentity(fileId, content.Length, ETag(content)),
                            "Docs/file.txt", interrupted, null));
            }

            string cachedChunk = Directory.EnumerateFiles(
                options.DownloadCacheDirectory, "00000001.chunk", SearchOption.AllDirectories).Single();
            await File.WriteAllBytesAsync(cachedChunk, Encoding.UTF8.GetBytes("wxyz"));

            await using MemoryStream resumed = new();
            RecordingProgress<SyncTransferProgress> progress = new();
            await new SdkRemoteFileSynchronizer(client, options).DownloadFileAsync(
                new RemoteFileDownloadIdentity(fileId, content.Length, ETag(content)),
                "Docs/file.txt", resumed, progress);

            Assert.Multiple(() =>
            {
                Assert.That(resumed.ToArray(), Is.EqualTo(content));
                Assert.That(
                    client.FilesClient.ChunkDownloads.Select(item => item.ChunkNumber),
                    Is.EqualTo(new[] { 0, 1, 2, 0, 2, 0, 1, 2 }));
                Assert.That(
                    progress.Values.Select(value => value.TransferredBytes),
                    Is.All.LessThanOrEqualTo(content.Length));
                Assert.That(progress.Values[^1].IsCompleted, Is.True);
                Assert.That(Directory.EnumerateDirectories(options.DownloadCacheDirectory), Is.Empty);
            });
        }

        [Test]
        public async Task DownloadFileAsync_CorruptedCachedChunkWithUnknownSize_DoesNotDoubleCountRetryProgress()
        {
            Guid fileId = Guid.NewGuid();
            byte[] content = Encoding.UTF8.GetBytes("abcdefghijkl");
            FakeCottonCloudClient client = new(chunkSizeBytes: 4);
            client.FilesClient.Downloads[fileId] = content;
            client.FilesClient.DownloadChunkSizeBytes = 4;
            client.FilesClient.InterruptedChunkNumber = 2;
            client.FilesClient.InterruptedChunkFailuresRemaining = 1;
            SdkRemoteFileSynchronizerOptions options = new()
            {
                DownloadCacheDirectory = Path.Combine(_root, "cache"),
                MaxDownloadChunkAttempts = 1,
                MaxConcurrentChunkDownloads = 1,
            };

            await using (MemoryStream interrupted = new())
            {
                Assert.ThrowsAsync<HttpIOException>(async () =>
                    await new SdkRemoteFileSynchronizer(client, options)
                        .DownloadFileAsync(new RemoteFileDownloadIdentity(fileId, null, ETag(content)),
                            "Docs/file.txt", interrupted, null));
            }

            string cachedChunk = Directory.EnumerateFiles(
                options.DownloadCacheDirectory, "00000001.chunk", SearchOption.AllDirectories).Single();
            await File.WriteAllBytesAsync(cachedChunk, Encoding.UTF8.GetBytes("wxyz"));

            await using MemoryStream resumed = new();
            RecordingProgress<SyncTransferProgress> progress = new();
            await new SdkRemoteFileSynchronizer(client, options).DownloadFileAsync(
                new RemoteFileDownloadIdentity(fileId, null, ETag(content)),
                "Docs/file.txt", resumed, progress);

            Assert.Multiple(() =>
            {
                Assert.That(resumed.ToArray(), Is.EqualTo(content));
                Assert.That(
                    progress.Values.Select(value => value.TransferredBytes),
                    Is.All.LessThanOrEqualTo(content.Length));
                Assert.That(progress.Values[^1].TransferredBytes, Is.EqualTo(content.Length));
                Assert.That(progress.Values[^1].IsCompleted, Is.True);
                Assert.That(Directory.EnumerateDirectories(options.DownloadCacheDirectory), Is.Empty);
            });
        }

        [Test]
        public async Task DownloadFileAsync_PersistentCorruptionAfterRefresh_FailsAndCleansCache()
        {
            Guid fileId = Guid.NewGuid();
            byte[] content = Encoding.UTF8.GetBytes("abcdefghijkl");
            FakeCottonCloudClient client = new(chunkSizeBytes: 4);
            client.FilesClient.Downloads[fileId] = content;
            client.FilesClient.DownloadChunkSizeBytes = 4;
            client.FilesClient.CorruptedChunkNumber = 1;
            client.FilesClient.CorruptedChunkResponsesRemaining = 2;
            SdkRemoteFileSynchronizerOptions options = new()
            {
                DownloadCacheDirectory = Path.Combine(_root, "cache"),
                MaxDownloadChunkAttempts = 1,
                MaxConcurrentChunkDownloads = 1,
            };

            await using MemoryStream destination = new();
            Assert.ThrowsAsync<InvalidDataException>(async () =>
                await new SdkRemoteFileSynchronizer(client, options).DownloadFileAsync(
                    new RemoteFileDownloadIdentity(fileId, content.Length, ETag(content)),
                    "Docs/file.txt", destination, null));

            Assert.Multiple(() =>
            {
                Assert.That(destination.Length, Is.Zero);
                Assert.That(
                    client.FilesClient.ChunkDownloads.Select(item => item.ChunkNumber),
                    Is.EqualTo(new[] { 0, 1, 2, 0, 1, 2 }));
                Assert.That(Directory.EnumerateDirectories(options.DownloadCacheDirectory), Is.Empty);
            });
        }
    }
}
