// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Cotton.Sdk;
using Cotton.Sdk.Auth;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.Desktop.Network;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Remote;
using static Cotton.Sync.Desktop.Tests.Platform.WindowsCloudFilesHydrationCoordinatorTests;

namespace Cotton.Sync.Desktop.Tests.Network
{
    public class CloudFilesBandwidthTests
    {
        [Test]
        public async Task FetchData_WholeFileAndRangeUseOneManualLimitThroughTheSdk()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("cotton-bandwidth-");
            try
            {
                const int length = 125000;
                byte[] content = new byte[length];
                Random.Shared.NextBytes(content);
                WindowsCloudFilesFetchDataRequest full = CreateFetchRequest(content, 0, length);
                WindowsCloudFilesPlaceholderIdentity identity = WindowsCloudFilesPlaceholderIdentity.Parse(full.FileIdentity);
                string etag = "sha256-" + identity.ContentHash;
                full = full with { FileIdentity = (identity with { ETag = etag }).ToBytes() };
                WindowsCloudFilesFetchDataRequest range = full with
                {
                    RequiredOffset = length / 2,
                    RequiredLength = length / 2,
                    OptionalLength = 0,
                };

                TransferBandwidth bandwidth = new();
                bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 2, 1));
                TransferTestHandler handler = new((request, _) => Task.FromResult(Respond(request, content, etag)));
                using HttpClient client = new(new BandwidthHttpHandler(handler, bandwidth, TimeSpan.FromSeconds(10)));
                InMemoryCottonTokenStore tokens = new();
                await tokens.SaveAsync(new() { AccessToken = "test", RefreshToken = "test" });
                await using CottonCloudClient sdk = new(client, tokens, new CottonSdkOptions
                {
                    BaseAddress = new Uri("https://cotton.example.test/"),
                });
                SdkRemoteFileSynchronizer files = new(sdk, new SdkRemoteFileSynchronizerOptions
                {
                    DownloadCacheDirectory = directory.FullName,
                });
                RemoteFileRangeSynchronizerCloudFilesContentProvider provider = new(files);
                FakeCloudFilesNativeApi fullSink = new();
                FakeCloudFilesNativeApi rangeSink = new();
                WindowsCloudFilesHydrationCoordinator first = new(provider, fullSink, directory.FullName);
                WindowsCloudFilesHydrationCoordinator second = new(provider, rangeSink, directory.FullName);

                Stopwatch elapsed = Stopwatch.StartNew();
                await Task.WhenAll(first.HandleFetchDataAsync(full), second.HandleFetchDataAsync(range))
                    .WaitAsync(TimeSpan.FromSeconds(10));

                Assert.That(elapsed.Elapsed.TotalMilliseconds, Is.GreaterThan(620));
                Assert.That(bandwidth.ActiveDownloads, Is.Zero);
                Assert.That(fullSink.Transfers.Single().Buffer.AsSpan(0, length).SequenceEqual(content), Is.True);
                WindowsCloudFilesTransferData part = rangeSink.Transfers.Single();
                long expectedOffset = length / 2 - length / 2 % WindowsCloudFilesTransferRangeResolver.Alignment;
                Assert.That(part.Offset, Is.EqualTo(expectedOffset));
                Assert.That(part.Length, Is.EqualTo(length - expectedOffset));
                Assert.That(part.Buffer.AsSpan(0, checked((int)part.Length)).SequenceEqual(content.AsSpan(
                    checked((int)part.Offset), checked((int)part.Length))), Is.True);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static HttpResponseMessage Respond(HttpRequestMessage request, byte[] content, string etag)
        {
            HttpResponseMessage response = new(HttpStatusCode.OK);
            response.Headers.ETag = new EntityTagHeaderValue($"\"{etag}\"");
            if (request.Headers.Range is not null)
            {
                RangeItemHeaderValue range = request.Headers.Range.Ranges.Single();
                int offset = checked((int)(range.From ?? 0));
                int length = range.To is null
                    ? content.Length - offset
                    : checked((int)(range.To.Value - offset + 1));
                response.StatusCode = HttpStatusCode.PartialContent;
                response.Content = new ByteArrayContent(content, offset, length);
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, content.Length);
            }
            else
            {
                response.Content = new ByteArrayContent(content);
                response.Headers.Add("X-Cotton-Chunk-Count", "1");
            }
            return response;
        }
    }
}
