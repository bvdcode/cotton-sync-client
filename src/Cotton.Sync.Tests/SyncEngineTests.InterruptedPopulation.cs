// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesUploadsLocalFilesLeftByInterruptedPopulation()
        {
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory("Photos");
            LocalFileSnapshot local = LocalFile("Photos/local.jpg", "local-content");
            FakeLocalFileScanner scanner = new(local);
            scanner.Directories.Add(LocalDirectory("Photos"));
            RemoteTreeSnapshot remoteTree = EmptyRemoteTree();
            remoteTree.Directories.Add(remoteDirectory);
            BlockingStreamingRemoteTreeCrawler remoteCrawler = new(
                _remoteRootNodeId,
                [],
                snapshotCrawlResult: remoteTree);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(stateStore, "Photos", remoteDirectory.Node);
            SyncEngine engine = new(
                scanner,
                remoteCrawler,
                remoteFiles,
                stateStore,
                remoteFilePlaceholderWriter: new FakeRemoteFilePlaceholderWriter());

            await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { InspectLocalTreeBeforeStreaming = true });

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", local.RelativePath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { local.RelativePath }));
                Assert.That(remoteCrawler.StreamingCrawlCalls, Is.Zero);
                Assert.That(state?.RemoteContentHash, Is.EqualTo(local.ContentHash));
            });
        }

        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesKeepsStreamingWhenInterruptedPopulationLeftOnlyPlaceholders()
        {
            NodeFileManifestDto tracked = RemoteFile("Photos/tracked.jpg", HashText("tracked"), sizeBytes: 11);
            NodeFileManifestDto untracked = RemoteFile("Photos/untracked.jpg", HashText("untracked"), sizeBytes: 12);
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory("Photos");
            FakeLocalFileScanner scanner = new(
                CloudFilesPlaceholderLocal("Photos/tracked.jpg", tracked.SizeBytes),
                CloudFilesPlaceholderLocal("Photos/untracked.jpg", untracked.SizeBytes));
            scanner.Directories.Add(LocalDirectory("Photos"));
            StreamingRemoteTreeCrawler remoteCrawler = new(
                _remoteRootNodeId,
                [
                    new RemoteFileSnapshot { RelativePath = "Photos/tracked.jpg", File = tracked },
                    new RemoteFileSnapshot { RelativePath = "Photos/untracked.jpg", File = untracked },
                ],
                [remoteDirectory]);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteFilePlaceholderWriter placeholderWriter = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(stateStore, "Photos", remoteDirectory.Node);
            await InsertPlaceholderBaselineAsync(stateStore, "Photos/tracked.jpg", tracked);
            SyncEngine engine = new(
                scanner,
                remoteCrawler,
                remoteFiles,
                stateStore,
                remoteFilePlaceholderWriter: placeholderWriter);

            await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { InspectLocalTreeBeforeStreaming = true });

            IReadOnlyList<SyncStateEntry> state = await stateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(remoteCrawler.StreamingCrawlCalls, Is.EqualTo(1));
                Assert.That(remoteCrawler.SnapshotCrawlCalls, Is.Zero);
                Assert.That(placeholderWriter.Requests.Select(request => request.RelativePath), Is.EqualTo(new[] { "Photos/untracked.jpg" }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(
                    state.Select(entry => entry.RelativePath),
                    Is.EquivalentTo(new[] { "Photos", "Photos/tracked.jpg", "Photos/untracked.jpg" }));
            });
        }
    }
}
