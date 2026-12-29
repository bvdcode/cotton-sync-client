// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_KeepRemoteDeletePlanRestoresMissingLocalFiles()
        {
            string[] relativePaths = ["Books/one.txt", "Books/two.txt", "Music/track.mp3"];
            NodeFileManifestDto[] remoteFiles = relativePaths
                .Select(path => RemoteFile(path, HashText(path), sizeBytes: path.Length))
                .ToArray();
            FakeRemoteFileSynchronizer synchronizer = new();
            foreach (NodeFileManifestDto remote in remoteFiles)
            {
                synchronizer.Downloads[remote.Id] = Encoding.UTF8.GetBytes(remote.Metadata["relativePath"]);
            }

            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(),
                RemoteTree(remoteFiles),
                synchronizer,
                out SqliteSyncStateStore stateStore);
            foreach (NodeFileManifestDto remote in remoteFiles)
            {
                await InsertBaselineAsync(stateStore, remote.Metadata["relativePath"], remote.ContentHash!, remote,
                    remote.SizeBytes);
            }

            SyncRunResult blocked = await engine.RunOnceAsync(Pair(), new SyncRunOptions
            {
                MaximumRemoteDeletesPerRun = 1,
            });
            const string marker = "Plan fingerprint ";
            string fingerprint = blocked.Activities
                .Select(activity => activity.Details)
                .Where(value => value is not null && value.Contains(marker, StringComparison.Ordinal))
                .Select(value => value!.Substring(value.IndexOf(marker, StringComparison.Ordinal) + marker.Length, 64))
                .Distinct(StringComparer.Ordinal)
                .Single();

            SyncRunResult restored = await engine.RunOnceAsync(Pair(), new SyncRunOptions
            {
                MaximumRemoteDeletesPerRun = 1,
                RestoreMissingLocalFiles = true,
                ApprovedRemoteDeletePlan = new RemoteDeletePlanApproval(
                    relativePaths.Length,
                    fingerprint,
                    restoreMissingLocalFiles: true),
            });

            IReadOnlyList<SyncStateEntry> remaining = await stateStore.LoadPairEntriesAsync("pair-a").ToListAsync();
            Assert.Multiple(() =>
            {
                Assert.That(blocked.RequiresUserAction, Is.True);
                Assert.That(restored.RequiresUserAction, Is.False, restored.ActionRequiredMessage);
                Assert.That(synchronizer.Deletes, Is.Empty);
                Assert.That(synchronizer.DownloadCalls, Is.EquivalentTo(remoteFiles.Select(file => file.Id)));
                Assert.That(remaining.Select(entry => entry.RelativePath), Is.EquivalentTo(relativePaths));
                Assert.That(relativePaths.All(path => File.Exists(Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)))),
                    Is.True);
            });
        }
    }
}
