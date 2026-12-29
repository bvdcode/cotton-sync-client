// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Sync.Local;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_KeepsTemporaryUploadFailureOutOfActivityFeed()
        {
            LocalFileSnapshot failed = LocalFile("network/fails.txt", "failed local content");
            LocalFileSnapshot healthy = LocalFile("network/ok.txt", "healthy content");
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.UploadFailureRelativePaths.Add(failed.RelativePath);
            List<SyncActivity> published = [];
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(failed, healthy),
                EmptyRemoteTree(),
                remoteFiles,
                out _);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(),
                new SyncRunOptions { ActivityProgress = new RecordingProgress<SyncActivity>(published.Add) });

            HttpRequestException? failure = Assert.Throws<HttpRequestException>(result.ThrowIfRemoteFailureDeferred);
            Assert.Multiple(() =>
            {
                Assert.That(failure!.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { failed.RelativePath }));
                Assert.That(published.Select(static activity => activity.RelativePath), Is.EqualTo(new[] { healthy.RelativePath }));
            });
        }
    }
}
