// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_ContinuesDownloadsWhenSeveralFilesInDirectoryFail()
        {
            byte[] firstFailedContent = Encoding.UTF8.GetBytes("first failed content");
            byte[] secondFailedContent = Encoding.UTF8.GetBytes("second failed content");
            byte[] healthyContent = Encoding.UTF8.GetBytes("healthy content");
            NodeFileManifestDto firstFailed = RemoteFile(
                "directory/first-fails.txt",
                Hash(firstFailedContent),
                sizeBytes: firstFailedContent.Length);
            NodeFileManifestDto secondFailed = RemoteFile(
                "directory/second-fails.txt",
                Hash(secondFailedContent),
                sizeBytes: secondFailedContent.Length);
            NodeFileManifestDto healthy = RemoteFile(
                "directory/healthy.txt",
                Hash(healthyContent),
                sizeBytes: healthyContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.PartialDownloadFailureIds.Add(firstFailed.Id);
            remoteFiles.PartialDownloadFailureIds.Add(secondFailed.Id);
            remoteFiles.Downloads[firstFailed.Id] = firstFailedContent;
            remoteFiles.Downloads[secondFailed.Id] = secondFailedContent;
            remoteFiles.Downloads[healthy.Id] = healthyContent;
            SyncEngine firstRun = CreateEngine(
                new FakeLocalFileScanner(),
                RemoteTree(firstFailed, secondFailed, healthy),
                remoteFiles,
                out SqliteSyncStateStore stateStore);

            SyncRunResult firstResult = await firstRun.RunOnceAsync(Pair());

            remoteFiles.PartialDownloadFailureIds.Clear();
            LocalFileSnapshot healthyLocal = LocalFile(healthy.Metadata["relativePath"], "healthy content");
            SyncEngine secondRun = new(
                new FakeLocalFileScanner(healthyLocal),
                new FakeRemoteTreeCrawler(RemoteTree(firstFailed, secondFailed, healthy)),
                remoteFiles,
                stateStore);

            SyncRunResult secondResult = await secondRun.RunOnceAsync(Pair());

            Assert.Multiple(() =>
            {
                Assert.That(firstResult.Activities.Single(activity => activity.RelativePath == firstFailed.Metadata["relativePath"]).Kind, Is.EqualTo(SyncActivityKind.Skipped));
                Assert.That(firstResult.Activities.Single(activity => activity.RelativePath == secondFailed.Metadata["relativePath"]).Kind, Is.EqualTo(SyncActivityKind.Skipped));
                Assert.That(firstResult.Activities.Single(activity => activity.RelativePath == healthy.Metadata["relativePath"]).Kind, Is.EqualTo(SyncActivityKind.Downloaded));
                Assert.That(firstResult.DeferredLocalPaths, Is.EquivalentTo(new[] { firstFailed.Metadata["relativePath"], secondFailed.Metadata["relativePath"] }));
                Assert.That(File.ReadAllText(Path.Combine(_root, healthy.Metadata["relativePath"])), Is.EqualTo("healthy content"));
                Assert.That(secondResult.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Downloaded, SyncActivityKind.Downloaded }));
                Assert.That(File.ReadAllText(Path.Combine(_root, firstFailed.Metadata["relativePath"])), Is.EqualTo("first failed content"));
                Assert.That(File.ReadAllText(Path.Combine(_root, secondFailed.Metadata["relativePath"])), Is.EqualTo("second failed content"));
            });
        }
    }
}
