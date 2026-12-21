// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.Desktop.Network;

namespace Cotton.Sync.Desktop.Tests.Network
{
    public class BandwidthHttpHandlerTests
    {
        private const int BytesPerMegabit = 125000;
        private const string ContentPath = "/api/v1/files/42/content";
        private const string RawPath = "/api/v1/chunks/raw?hash=sample";

        [TestCase(BandwidthMode.Adaptive)]
        [TestCase(BandwidthMode.Manual)]
        public async Task ParallelDownloads_BoundOutstandingContentAcrossClientsAndReleaseOnDispose(BandwidthMode mode)
        {
            TransferBandwidth bandwidth = new();
            bandwidth.Apply(new BandwidthPreferences(mode, 8, 4));
            using HttpClient first = CreateClient(bandwidth, (_, _) => RangeResponseAsync([1]));
            using HttpClient second = CreateClient(bandwidth, (_, _) => RangeResponseAsync([2]));
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            using HttpResponseMessage a = await OpenChunkAsync(first, timeout.Token);
            using HttpResponseMessage b = await OpenChunkAsync(second, timeout.Token);
            using HttpResponseMessage c = await OpenChunkAsync(first, timeout.Token);
            using HttpResponseMessage d = await OpenChunkAsync(second, timeout.Token);
            using CancellationTokenSource cancellation = new();
            Task<HttpResponseMessage> cancelled = OpenChunkAsync(first, cancellation.Token);
            Assert.That(cancelled.IsCompleted, Is.False);
            await cancellation.CancelAsync();
            Assert.CatchAsync<OperationCanceledException>(async () => await cancelled);
            Task<HttpResponseMessage> queued = OpenChunkAsync(second, timeout.Token);
            Assert.That(queued.IsCompleted, Is.False);

            using HttpResponseMessage metadata = await first.GetAsync("/api/v1/nodes", timeout.Token);
            a.Dispose();
            a.Dispose();
            using HttpResponseMessage next = await queued;
            Assert.That(await next.Content.ReadAsByteArrayAsync(timeout.Token), Is.EqualTo(new byte[] { 2 }));
        }

        [Test]
        public async Task FailedAndUnlimitedRequestsDoNotHoldDownloadSlots()
        {
            TransferBandwidth bandwidth = new();
            using HttpClient failing = CreateClient(bandwidth,
                (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Disconnected")));
            Assert.ThrowsAsync<HttpRequestException>(async () => await OpenChunkAsync(failing, CancellationToken.None));
            Assert.That(bandwidth.ActiveDownloads, Is.Zero);

            using HttpClient denied = CreateClient(bandwidth,
                (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
            using HttpResponseMessage error = await OpenChunkAsync(denied, CancellationToken.None);
            Assert.That(bandwidth.ActiveDownloads, Is.Zero);

            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Unlimited, 1, 1));
            using HttpClient free = CreateClient(bandwidth, (_, _) => RangeResponseAsync([3]));
            using HttpResponseMessage response = await OpenChunkAsync(free, CancellationToken.None);
            Assert.That(bandwidth.ActiveDownloads, Is.Zero);
            Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(new byte[] { 3 }));
        }

        private static Task<HttpResponseMessage> OpenChunkAsync(HttpClient client, CancellationToken token)
        {
            return client.GetAsync(ContentPath + "?chunkNumber=0", HttpCompletionOption.ResponseHeadersRead, token);
        }

        [Test]
        public async Task Manual_ParallelContentAndRangeReadsShareOneDownloadBudget()
        {
            TransferBandwidth bandwidth = new();
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 2, 1));
            byte[] bytes = new byte[BytesPerMegabit / 2];
            Random.Shared.NextBytes(bytes);
            using HttpClient first = CreateClient(bandwidth, (_, _) => RangeResponseAsync(bytes));
            using HttpClient second = CreateClient(bandwidth, (_, _) => RangeResponseAsync(bytes));
            Stopwatch elapsed = Stopwatch.StartNew();
            await Task.WhenAll(
                CheckDownloadAsync(first, ContentPath + "?download=false", bytes),
                CheckDownloadAsync(second, ContentPath + "?chunkNumber=0", bytes));
            Assert.That(elapsed.Elapsed.TotalMilliseconds, Is.GreaterThan(400));
            Assert.That(bandwidth.Upload.BytesPerSecond, Is.EqualTo(BytesPerMegabit));
        }

        [Test]
        public async Task Manual_UploadPacesRawBytesAndLeavesSourceAvailableForAuthenticationRetry()
        {
            TransferBandwidth bandwidth = new();
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 8, 1));
            byte[] bytes = new byte[BytesPerMegabit / 2];
            Random.Shared.NextBytes(bytes);
            using MemoryStream source = new(bytes);
            using StreamContent original = new(source);
            original.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using HttpClient client = CreateClient(bandwidth, async (request, token) =>
            {
                HttpContent body = request.Content!;
                Assert.That(body.Headers.ContentLength, Is.EqualTo(bytes.Length));
                Assert.That(body.Headers.ContentType?.MediaType, Is.EqualTo("application/octet-stream"));
                byte[] received = await body.ReadAsByteArrayAsync(token);
                Assert.That(received.AsSpan().SequenceEqual(bytes), Is.True);
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            });
            using HttpRequestMessage upload = new(HttpMethod.Post, RawPath) { Content = original };
            Stopwatch elapsed = Stopwatch.StartNew();
            using HttpResponseMessage response = await client.SendAsync(upload);
            Assert.That(elapsed.Elapsed.TotalMilliseconds, Is.GreaterThan(400));
            Assert.That(upload.Content, Is.SameAs(original));
            Assert.That(source.CanSeek, Is.True);
            source.Position = 0;
            Assert.That(source.ReadByte(), Is.EqualTo(bytes[0]));
        }

        [Test]
        public async Task Manual_AlreadyOpenTransferCanBeCancelledOrSwitchedToUnlimited()
        {
            TransferBandwidth bandwidth = new();
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 1, 1));
            byte[] bytes = new byte[BytesPerMegabit * 4];
            using HttpClient client = CreateClient(bandwidth, (_, _) => RangeResponseAsync(bytes));
            using CancellationTokenSource cancellation = new();
            Task<byte[]> cancelled = client.GetByteArrayAsync(ContentPath, cancellation.Token);
            Task<byte[]> remaining = client.GetByteArrayAsync(ContentPath);
            Assert.That(remaining.IsCompleted, Is.False);
            await cancellation.CancelAsync();
            Assert.CatchAsync<OperationCanceledException>(async () => await cancelled);
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Unlimited, 1, 1));
            byte[] received = await remaining.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.That(received.Length, Is.EqualTo(bytes.Length));
        }

        [Test]
        public async Task Upload_ExcludesPacingButCancelsStalledNetworkOperations()
        {
            TransferBandwidth bandwidth = new();
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 8, 1));
            using TransferTestHandler handler = new(async (request, token) =>
            {
                if (request.Content is null)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                else
                {
                    await request.Content.CopyToAsync(Stream.Null, token);
                }

                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            using HttpClient client = new(new BandwidthHttpHandler(handler, bandwidth, TimeSpan.FromMilliseconds(400)))
            {
                BaseAddress = new Uri("https://cotton.example.test/"),
                Timeout = TimeSpan.FromSeconds(5),
            };
            using StreamContent content = new(new MemoryStream(new byte[BytesPerMegabit]));
            using HttpResponseMessage response = await client.PostAsync(RawPath, content);
            Assert.That(response.IsSuccessStatusCode, Is.True);
            Assert.CatchAsync<OperationCanceledException>(async () => await client.GetAsync("/api/v1/nodes")
                .WaitAsync(TimeSpan.FromSeconds(3)));
        }

        [Test]
        public async Task MetadataAndHttpErrors_RetainOriginalBody()
        {
            TransferBandwidth bandwidth = new();
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 1, 1));
            using StringContent metadata = new("info");
            using StringContent error = new("expired");
            using HttpClient client = CreateClient(bandwidth, (request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ContentPath
                    ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = error }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = metadata }));
            using HttpResponseMessage listing = await client.GetAsync("/api/v1/nodes");
            using HttpResponseMessage unauthorized = await client.GetAsync(ContentPath);
            Assert.That(listing.Content, Is.SameAs(metadata));
            Assert.That(unauthorized.Content, Is.SameAs(error));
        }

        [TestCase("/api/v1/nodes")]
        [TestCase("/api/v1/chunks/sample/exists")]
        public async Task MetadataDeadlineCoversTheResponseBody(string path)
        {
            Pipe body = new();
            using HttpClient client = new(new BandwidthHttpHandler(
                new TransferTestHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(body.Reader.AsStream()),
                })), new TransferBandwidth(), TimeSpan.FromMilliseconds(150)))
            {
                BaseAddress = new Uri("https://cotton.example.test/"),
                Timeout = Timeout.InfiniteTimeSpan,
            };

            try
            {
                using CancellationTokenSource caller = new(TimeSpan.FromSeconds(3));
                TaskCanceledException? timeout = Assert.ThrowsAsync<TaskCanceledException>(async () =>
                {
                    using HttpResponseMessage response = await client.GetAsync(path, caller.Token);
                });
                Assert.That(timeout?.InnerException, Is.TypeOf<TimeoutException>());
                Assert.That(caller.IsCancellationRequested, Is.False);
            }
            finally
            {
                await body.Writer.CompleteAsync();
            }
        }

        private static HttpClient CreateClient(
            TransferBandwidth bandwidth,
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            return new HttpClient(new BandwidthHttpHandler(new TransferTestHandler(send), bandwidth, TimeSpan.FromSeconds(5)))
            {
                BaseAddress = new Uri("https://cotton.example.test/"),
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }

        private static Task<HttpResponseMessage> RangeResponseAsync(byte[] bytes)
        {
            ByteArrayContent content = new(bytes);
            content.Headers.ContentRange = new ContentRangeHeaderValue(0, bytes.Length - 1, bytes.Length);
            content.Headers.Add("X-Chunk-Count", "1");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        }

        private static async Task CheckDownloadAsync(HttpClient client, string path, byte[] bytes)
        {
            using HttpResponseMessage response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead);
            HttpContent content = response.Content;
            Assert.That(content.Headers.ContentLength, Is.EqualTo(bytes.Length));
            Assert.That(content.Headers.ContentRange?.To, Is.EqualTo(bytes.Length - 1));
            Assert.That(content.Headers.GetValues("X-Chunk-Count"), Is.EqualTo(new[] { "1" }));
            await using Stream stream = await content.ReadAsStreamAsync();
            byte[] received = new byte[bytes.Length];
            await stream.ReadExactlyAsync(received);
            Assert.That(received.AsSpan().SequenceEqual(bytes), Is.True);
        }
    }
}
