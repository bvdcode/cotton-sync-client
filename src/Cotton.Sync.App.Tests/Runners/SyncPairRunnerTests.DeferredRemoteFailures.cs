// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.Status;

namespace Cotton.Sync.App.Tests.Runners
{
    public partial class SyncPairRunnerTests
    {
        [TestCase(HttpStatusCode.ServiceUnavailable)]
        [TestCase((HttpStatusCode)425)]
        public void SyncNowAsync_GoesOfflineWhenServerKeepsRejectingUploads(HttpStatusCode statusCode)
        {
            DeferredRemoteFailureEngine engine = new(statusCode, failuresBeforeSuccess: int.MaxValue);
            SyncPairRunner runner = CreateRunner(
                CreatePair(isEnabled: true),
                new SyncEnginePairWork(engine),
                NoDelayRetryOptions());

            Assert.ThrowsAsync<HttpRequestException>(async () => await runner.SyncNowAsync());

            Assert.Multiple(() =>
            {
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Offline));
                Assert.That(
                    runner.Status.LastError,
                    Is.EqualTo("Cotton Cloud is temporarily unavailable. Cotton Sync will retry automatically."));
            });
        }

        [Test]
        public async Task SyncNowAsync_RecoversWhenServerAcceptsUploadsAgain()
        {
            DeferredRemoteFailureEngine engine = new(HttpStatusCode.ServiceUnavailable, failuresBeforeSuccess: 1);
            SyncPairRunner runner = CreateRunner(
                CreatePair(isEnabled: true),
                new SyncEnginePairWork(engine),
                NoDelayRetryOptions());

            await runner.SyncNowAsync();

            Assert.Multiple(() =>
            {
                Assert.That(engine.RunCount, Is.EqualTo(2));
                Assert.That(runner.Status.State, Is.EqualTo(SyncPairRunState.Idle));
                Assert.That(runner.Status.LastError, Is.Null);
            });
        }

        private class DeferredRemoteFailureEngine(HttpStatusCode statusCode, int failuresBeforeSuccess) : ISyncEngine
        {
            public int RunCount { get; private set; }

            public Task<SyncRunResult> RunOnceAsync(
                SyncPair syncPair,
                SyncRunOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                SyncRunResult result = new();
                if (RunCount < failuresBeforeSuccess)
                {
                    result.RecordDeferredRemoteFailure(
                        "Documents/report.txt",
                        new HttpRequestException("Upload rejected.", null, statusCode));
                }

                RunCount++;
                return Task.FromResult(result);
            }
        }
    }
}
