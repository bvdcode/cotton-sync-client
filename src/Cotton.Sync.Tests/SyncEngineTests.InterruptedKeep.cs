// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Globalization;
using System.Net;
using System.Text;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_InterruptedKeepNeverDeletesRemainingCloudFiles()
        {
            string[] relativePaths = ["one.txt", "two.txt", "three.txt"];
            NodeFileManifestDto[] remotes = relativePaths
                .Select(path => RemoteFile(path, HashText(path), sizeBytes: path.Length))
                .ToArray();
            FakeRemoteFileSynchronizer synchronizer = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            foreach (NodeFileManifestDto remote in remotes)
            {
                string path = remote.Metadata["relativePath"];
                synchronizer.Downloads[remote.Id] = Encoding.UTF8.GetBytes(path);
                await InsertBaselineAsync(stateStore, path, remote.ContentHash!, remote, remote.SizeBytes);
            }

            SyncEngine engine = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(RemoteTree(remotes)),
                synchronizer,
                stateStore);
            SyncRunResult blocked = await engine.RunOnceAsync(Pair(), new SyncRunOptions { MaximumRemoteDeletesPerRun = 1 });
            synchronizer.DownloadFailureStatuses[remotes[^1].Id] = HttpStatusCode.ServiceUnavailable;

            await engine.RunOnceAsync(Pair(), CreateKeepOptions(blocked, relativePaths.Length));
            synchronizer.DownloadFailureStatuses.Clear();
            await engine.RunOnceAsync(Pair(), new SyncRunOptions { MaximumRemoteDeletesPerRun = 1 });

            Assert.Multiple(() =>
            {
                Assert.That(synchronizer.Deletes, Is.Empty);
                Assert.That(relativePaths.All(path => File.Exists(Path.Combine(_root, path))), Is.True);
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror, false)]
        [TestCase(SyncPairMaterializationMode.FullMirror, true)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, false)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, true)]
        public async Task RunOnceAsync_KeepRestoresMissingFolderWithoutDeletingCloudContent(
            SyncPairMaterializationMode materializationMode,
            bool scoped)
        {
            const string folderPath = "Library";
            string[] filePaths = ["Library/book.txt", "one.txt", "two.txt"];
            RemoteDirectorySnapshot folder = RemoteDirectory(folderPath);
            NodeFileManifestDto[] remotes = filePaths
                .Select(path => RemoteFile(path, HashText(path), sizeBytes: path.Length))
                .ToArray();
            remotes[0].NodeId = folder.Node.Id;
            RemoteTreeSnapshot remoteTree = RemoteTree(remotes);
            remoteTree.Directories.Add(folder);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertDirectoryBaselineAsync(stateStore, folderPath, folder.Node);
            foreach (NodeFileManifestDto remote in remotes)
            {
                string path = remote.Metadata["relativePath"];
                remoteFiles.Downloads[remote.Id] = Encoding.UTF8.GetBytes(path);
                await InsertBaselineAsync(stateStore, path, remote.ContentHash!, remote, remote.SizeBytes);
            }

            SyncEngine engine = new(
                new LocalFileScanner(),
                new FakeRemoteTreeCrawler(remoteTree),
                remoteFiles,
                stateStore,
                remoteDirectories: remoteDirectories,
                remoteFilePlaceholderWriter: new FakeRemoteFilePlaceholderWriter());
            SyncPair pair = Pair(materializationMode);
            string[] deletedPaths = [.. filePaths, folderPath];
            SyncRunScope scope = scoped
                ? SyncRunScope.ForLocalChangedPaths(deletedPaths, deletedPaths)
                : SyncRunScope.Full;
            SyncRunResult blocked = await engine.RunOnceAsync(
                pair,
                new SyncRunOptions { MaximumRemoteDeletesPerRun = 1, Scope = scope });
            SyncRunOptions keepOptions = CreateKeepOptions(blocked, ReadDeleteCount(blocked));
            keepOptions.Scope = scope;

            SyncRunResult kept = await engine.RunOnceAsync(pair, keepOptions);

            IReadOnlyList<SyncStateEntry> entries = await stateStore.LoadPairEntriesAsync("pair-a").ToListAsync();
            Assert.Multiple(() =>
            {
                Assert.That(kept.RequiresUserAction, Is.False, kept.ActionRequiredMessage);
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(Directory.Exists(Path.Combine(_root, folderPath)), Is.True);
                Assert.That(
                    entries.Select(static entry => entry.RelativePath),
                    Is.EquivalentTo(filePaths.Append(folderPath)));
            });
        }

        private static int ReadDeleteCount(SyncRunResult blocked)
        {
            string details = blocked.ActionRequiredMessage!;
            return int.Parse(
                details.Split(" pending deletes", StringSplitOptions.None)[0].Split(' ')[^1],
                CultureInfo.InvariantCulture);
        }

        private static SyncRunOptions CreateKeepOptions(SyncRunResult blocked, int deleteCount)
        {
            const string marker = "Plan fingerprint ";
            string details = blocked.ActionRequiredMessage!;
            string fingerprint = details.Substring(details.IndexOf(marker, StringComparison.Ordinal) + marker.Length, 64);
            return new SyncRunOptions
            {
                MaximumRemoteDeletesPerRun = 1,
                RestoreMissingLocalFiles = true,
                ApprovedRemoteDeletePlan = new RemoteDeletePlanApproval(deleteCount, fingerprint, restoreMissingLocalFiles: true),
            };
        }
    }
}
