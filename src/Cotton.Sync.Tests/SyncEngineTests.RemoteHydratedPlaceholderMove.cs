// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPlaceholderHydrationState.Hydrated)]
        [TestCase(SyncPlaceholderHydrationState.RemoteOnly)]
        public async Task RunOnceAsync_FollowsRemoteMoveOfDownloadedPlaceholderWithoutTransfer(
            SyncPlaceholderHydrationState trackedState)
        {
            PlaceholderMoveScenario scenario = await RunPlaceholderMoveAsync(
                trackedState, localContent: "baseline", remoteContent: "baseline");

            Assert.Multiple(() =>
            {
                AssertPlaceholderMoved(scenario, "baseline");
                Assert.That(scenario.RemoteFiles.DownloadCalls, Is.Empty);
                Assert.That(scenario.RemoteFiles.Uploads, Is.Empty);
                Assert.That(
                    scenario.Result.Activities.Select(activity => activity.Kind),
                    Is.EqualTo(new[] { SyncActivityKind.Moved, SyncActivityKind.Converged }));
            });
        }

        [TestCase(SyncPlaceholderHydrationState.Hydrated)]
        [TestCase(SyncPlaceholderHydrationState.RemoteOnly)]
        public async Task RunOnceAsync_FollowsRemoteMoveAndEditOfDownloadedPlaceholder(
            SyncPlaceholderHydrationState trackedState)
        {
            PlaceholderMoveScenario scenario = await RunPlaceholderMoveAsync(
                trackedState, localContent: "baseline", remoteContent: "edited in the cloud");

            Assert.Multiple(() =>
            {
                AssertPlaceholderMoved(scenario, "edited in the cloud");
                Assert.That(scenario.RemoteFiles.Uploads, Is.Empty);
                Assert.That(
                    scenario.Result.Activities.Select(activity => activity.Kind),
                    Is.EqualTo(new[] { SyncActivityKind.Moved, SyncActivityKind.Downloaded }));
            });
        }

        [TestCase(SyncPlaceholderHydrationState.Hydrated)]
        [TestCase(SyncPlaceholderHydrationState.RemoteOnly)]
        public async Task RunOnceAsync_KeepsLocalEditWhenDownloadedPlaceholderMovesRemotely(
            SyncPlaceholderHydrationState trackedState)
        {
            PlaceholderMoveScenario scenario = await RunPlaceholderMoveAsync(
                trackedState, localContent: "edited on this device", remoteContent: "baseline");

            Assert.Multiple(() =>
            {
                AssertPlaceholderMoved(scenario, "edited on this device");
                Assert.That(scenario.RemoteFiles.DownloadCalls, Is.Empty);
                Assert.That(
                    scenario.RemoteFiles.Uploads.Select(upload => upload.RelativePath),
                    Is.EqualTo(new[] { "Archive/report.txt" }));
            });
        }

        private async Task<PlaceholderMoveScenario> RunPlaceholderMoveAsync(
            SyncPlaceholderHydrationState trackedState,
            string localContent,
            string remoteContent)
        {
            const string sourcePath = "Inbox/report.txt";
            const string targetPath = "Archive/report.txt";
            const string baselineContent = "baseline";
            Guid remoteFileId = Guid.NewGuid();
            NodeFileManifestDto baseline = RemoteFile(
                sourcePath, HashText(baselineContent), remoteFileId, baselineContent.Length);
            NodeFileManifestDto moved = RemoteFile(
                targetPath, HashText(remoteContent), remoteFileId, remoteContent.Length);
            WriteFile(sourcePath, localContent);
            LocalFileSnapshot local = LocalFile(sourcePath, localContent);
            local.IsCloudFilesPlaceholder = true;
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteFileId] = Encoding.UTF8.GetBytes(remoteContent);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(moved),
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: new FakeRemoteFilePlaceholderWriter
                {
                    UnavailableReason = "The moved file is not in sync.",
                });
            bool isHydrated = trackedState == SyncPlaceholderHydrationState.Hydrated;
            await stateStore.UpsertAsync(new SyncStateEntry
            {
                SyncPairId = "pair-a",
                RelativePath = sourcePath,
                Kind = SyncEntryKind.File,
                LocalContentHash = isHydrated ? baseline.ContentHash : null,
                LocalLastWriteUtc = isHydrated ? baseline.UpdatedAt : null,
                LocalSizeBytes = isHydrated ? baseline.SizeBytes : null,
                RemoteNodeId = baseline.NodeId,
                RemoteFileId = baseline.Id,
                RemoteFileManifestId = baseline.FileManifestId,
                RemoteSizeBytes = baseline.SizeBytes,
                RemoteContentHash = baseline.ContentHash,
                RemoteETag = baseline.ETag,
                PlaceholderIdentity = [0x43, 0x4F, 0x54, 0x54, 0x4F, 0x4E],
                PlaceholderHydrationState = trackedState,
                SyncedAtUtc = baseline.UpdatedAt,
            });

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            return new PlaceholderMoveScenario(
                result, remoteFiles, await stateStore.LoadPairAsync("pair-a"));
        }

        private void AssertPlaceholderMoved(PlaceholderMoveScenario scenario, string expectedContent)
        {
            Assert.That(File.Exists(Path.Combine(_root, "Inbox/report.txt")), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(_root, "Archive/report.txt")), Is.EqualTo(expectedContent));
            Assert.That(scenario.Result.RequiresUserAction, Is.False, scenario.Result.ActionRequiredMessage);
            Assert.That(scenario.RemoteFiles.Moves, Is.Empty);
            Assert.That(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories), Is.Empty);
            SyncStateEntry state = scenario.State.Single(entry => entry.Kind == SyncEntryKind.File);
            Assert.That(state.RelativePath, Is.EqualTo("Archive/report.txt"));
            Assert.That(state.LocalContentHash, Is.EqualTo(HashText(expectedContent)));
        }

        private record PlaceholderMoveScenario(
            SyncRunResult Result,
            FakeRemoteFileSynchronizer RemoteFiles,
            IReadOnlyList<SyncStateEntry> State);
    }
}
