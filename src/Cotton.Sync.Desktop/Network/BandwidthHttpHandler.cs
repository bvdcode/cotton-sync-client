// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.Net.Http.Headers;

namespace Cotton.Sync.Desktop.Network
{
    internal class BandwidthHttpHandler(
        HttpMessageHandler innerHandler, TransferBandwidth bandwidth, TimeSpan requestTimeout)
        : DelegatingHandler(innerHandler)
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/content", StringComparison.Ordinal)
                && path.Contains(Routes.V1.Files + "/", StringComparison.Ordinal))
            {
                return await DownloadAsync(request, deadline).ConfigureAwait(false);
            }

            deadline.CancelAfter(requestTimeout);
            if (request.Method == HttpMethod.Post && request.Content is not null
                && path.EndsWith(Routes.V1.Chunks + "/raw", StringComparison.Ordinal))
            {
                return await UploadAsync(request, deadline).ConfigureAwait(false);
            }

            return await SendMetadataAsync(request, path, deadline.Token).ConfigureAwait(false);
        }

        private async Task<HttpResponseMessage> SendMetadataAsync(
            HttpRequestMessage request, string path, CancellationToken cancellationToken)
        {
            long start = Stopwatch.GetTimestamp();
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            bool ready = false;
            try
            {
                if (request.Method == HttpMethod.Get && response.IsSuccessStatusCode
                    && path.EndsWith("/exists", StringComparison.Ordinal)
                    && path.Contains(Routes.V1.Chunks + "/", StringComparison.Ordinal))
                {
                    bandwidth.Upload.RecordLatency(Stopwatch.GetElapsedTime(start));
                }
                else if (request.Method == HttpMethod.Post && path.EndsWith(Routes.V1.Auth + "/refresh", StringComparison.Ordinal))
                {
                    // The SDK uses the client timeout for both headers and the refresh response body.
                    await response.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
                }

                ready = true;
                return response;
            }
            finally
            {
                if (!ready)
                {
                    response.Dispose();
                }
            }
        }

        private async Task<HttpResponseMessage> UploadAsync(HttpRequestMessage request, CancellationTokenSource deadline)
        {
            HttpContent original = request.Content!;
            Stream body = await original.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            PacedReadStream stream = new(body, bandwidth.Upload, uploadDeadline: deadline, requestTimeout: requestTimeout);
            using StreamContent paced = Wrap(stream, original.Headers);
            (TimeSpan Start, long Bytes) upload = bandwidth.Upload.StartUpload();
            request.Content = paced;
            try
            {
                HttpResponseMessage response = await base.SendAsync(request, deadline.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode && stream.LastUploadWrite is TimeSpan lastWrite)
                {
                    bandwidth.Upload.RecordUploadResponse(upload, lastWrite);
                }

                return response;
            }
            finally
            {
                // The SDK rewinds the same source after refreshing an expired session.
                request.Content = original;
            }
        }

        private async Task<HttpResponseMessage> DownloadAsync(HttpRequestMessage request, CancellationTokenSource deadline)
        {
            SemaphoreSlim? slot = await bandwidth.AcquireDownloadAsync(deadline.Token).ConfigureAwait(false);
            HttpResponseMessage? response = null;
            bool ready = false;
            try
            {
                deadline.CancelAfter(requestTimeout);
                long start = Stopwatch.GetTimestamp();
                response = await base.SendAsync(request, deadline.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    bandwidth.Download.RecordLatency(Stopwatch.GetElapsedTime(start));
                    HttpContent original = response.Content;
                    Stream body = await original.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                    PacedReadStream paced = new(body, bandwidth.Download, original, downloadSlot: slot);
                    response.Content = Wrap(paced, original.Headers);
                    slot = null;
                }

                ready = true;
                return response;
            }
            finally
            {
                slot?.Release();
                if (!ready)
                {
                    response?.Dispose();
                }
            }
        }

        private static StreamContent Wrap(PacedReadStream stream, HttpContentHeaders headers)
        {
            StreamContent content = new(stream);
            content.Headers.ContentLength = headers.ContentLength;
            foreach (KeyValuePair<string, IEnumerable<string>> header in headers)
            {
                if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            return content;
        }
    }
}
