// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_ContinuesHealthyDownloadsAfterLockedFailure()
        {
            byte[] failedContent = Encoding.UTF8.GetBytes("locked remote content");
            byte[] healthyContent = Encoding.UTF8.GetBytes("healthy remote content");
            NodeFileManifestDto failed = RemoteFile(
                "network/a-locked.txt",
                Hash(failedContent),
                sizeBytes: failedContent.Length);
            NodeFileManifestDto healthy = RemoteFile(
                "network/z-healthy.txt",
                Hash(healthyContent),
                sizeBytes: healthyContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.BeforeDownload = nodeFileId =>
            {
                if (nodeFileId == failed.Id)
                {
                    throw new HttpRequestException(
                        "Remote download is locked.",
                        inner: null,
                        HttpStatusCode.Locked);
                }
            };
            remoteFiles.Downloads[failed.Id] = failedContent;
            remoteFiles.Downloads[healthy.Id] = healthyContent;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(),
                RemoteTree(failed, healthy),
                remoteFiles,
                out SqliteSyncStateStore stateStore);

            SyncRunResult result = await engine.RunOnceAsync(Pair());
            SyncStateEntry? failedEntry = await stateStore.GetAsync("pair-a", failed.Metadata["relativePath"]);
            SyncStateEntry? healthyEntry = await stateStore.GetAsync("pair-a", healthy.Metadata["relativePath"]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Activities.Select(static activity => activity.Kind), Is.EqualTo(new[]
                {
                    SyncActivityKind.Skipped,
                    SyncActivityKind.Downloaded,
                }));
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { failed.Metadata["relativePath"] }));
                Assert.That(File.Exists(Path.Combine(_root, "network", "a-locked.txt")), Is.False);
                Assert.That(File.ReadAllText(Path.Combine(_root, "network", "z-healthy.txt")),
                    Is.EqualTo("healthy remote content"));
                Assert.That(failedEntry, Is.Null);
                Assert.That(healthyEntry, Is.Not.Null);
            });
        }
    }
}
