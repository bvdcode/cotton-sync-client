// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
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
