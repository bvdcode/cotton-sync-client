// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_OnlineOnlyFileMovedAgainIsFollowedAfterTheCloudDateChanged()
        {
            const string trackedPath = "Books/lesson.pdf";
            const string finalPath = "Notes/lesson.pdf";
            NodeFileManifestDto remote = RemoteFile(trackedPath, HashText("lesson"));
            LocalFileSnapshot target = CloudFilesPlaceholderLocal(finalPath, remote.SizeBytes);
            target.LastWriteUtc = remote.UpdatedAt.AddMinutes(-5);

            (SyncRunResult result, FakeRemoteFileSynchronizer files) = await RunDeletedPlaceholdersAsync(
                [remote],
                [trackedPath],
                [target],
                new Dictionary<string, Guid> { [finalPath] = remote.Id });

            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => (move.RelativePath, move.ExistingRemoteFile.Id)),
                    Is.EqualTo(new[] { (finalPath, remote.Id) }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(result.HasDeferredLocalPaths, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_UnreadableFileAmongOthersProtectsItsPossibleSource()
        {
            const string sourcePath = "Archive/lesson.pdf";
            const string unreadablePath = "Books/lesson.pdf";
            const string foreignPath = "Books/other.pdf";
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText("lesson"));
            LocalFileSnapshot unreadable = CloudFilesPlaceholderLocal(unreadablePath, remote.SizeBytes);
            unreadable.LastWriteUtc = remote.UpdatedAt.AddMinutes(-5);
            LocalFileSnapshot foreign = CloudFilesPlaceholderLocal(foreignPath, remote.SizeBytes);

            (SyncRunResult result, FakeRemoteFileSynchronizer files) = await RunDeletedPlaceholdersAsync(
                [remote],
                [sourcePath],
                [unreadable, foreign],
                new Dictionary<string, Guid> { [foreignPath] = Guid.NewGuid() });

            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(result.DeferredLocalPaths, Does.Contain(sourcePath));
            });
        }

        [Test]
        public async Task RunOnceAsync_PostponedMovesDoNotCountAsPendingDeletes()
        {
            const string firstPath = "Archive/first.pdf";
            const string secondPath = "Archive/second.pdf";
            const string deletedPath = "Archive/draft.pdf";
            const string targetPath = "Books/lesson.pdf";
            NodeFileManifestDto first = RemoteFile(firstPath, HashText("lesson"), sizeBytes: 100);
            NodeFileManifestDto second = RemoteFile(secondPath, HashText("other"), sizeBytes: 100);
            NodeFileManifestDto deleted = RemoteFile(deletedPath, HashText("draft"), sizeBytes: 200);

            (SyncRunResult result, FakeRemoteFileSynchronizer files) = await RunDeletedPlaceholdersAsync(
                [first, second, deleted],
                [firstPath, secondPath, deletedPath],
                [CloudFilesPlaceholderLocal(targetPath, 100)],
                [],
                maximumRemoteDeletes: 1);

            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes.Select(delete => delete.NodeFileId), Is.EqualTo(new[] { deleted.Id }));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.DeferredLocalPaths, Is.EquivalentTo(new[] { firstPath, secondPath }));
            });
        }

        [Test]
        public async Task RunOnceAsync_OnlineOnlyFileThatLeavesDuringTheRefreshStaysTracked()
        {
            const string sourcePath = "Archive/lesson.pdf";
            const string targetPath = "Books/lesson.pdf";
            NodeFileManifestDto remote = RemoteFile(sourcePath, HashText("lesson"));
            LocalFileSnapshot target = CloudFilesPlaceholderLocal(targetPath, remote.SizeBytes);
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, sourcePath, remote);
            IdentifiedPlaceholderWriter writer = new(new Dictionary<string, Guid> { [targetPath] = remote.Id })
            {
                Failure = new LocalPlaceholderMissingException(targetPath, new FileNotFoundException()),
            };
            SyncEngine engine = new(
                new FakeLocalFileScanner(target),
                new DescendantPathRemoteTreeCrawler(RemoteTree(remote)),
                files,
                store,
                remoteFilePlaceholderWriter: writer);

            await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths([sourcePath, targetPath], [sourcePath]),
                });

            IReadOnlyList<SyncStateEntry> entries = await store.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { targetPath }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(entries.Select(entry => (entry.RelativePath, entry.RemoteFileId)),
                    Is.EqualTo(new[] { (targetPath, (Guid?)remote.Id) }));
                Assert.That(writer.Requests.Select(static request => request.MustExist), Is.All.True);
            });
        }

        private async Task<(SyncRunResult Result, FakeRemoteFileSynchronizer Files)> RunDeletedPlaceholdersAsync(
            NodeFileManifestDto[] remoteFiles,
            string[] sourcePaths,
            LocalFileSnapshot[] targets,
            Dictionary<string, Guid> ids,
            int maximumRemoteDeletes = 100)
        {
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            for (int index = 0; index < sourcePaths.Length; index++)
            {
                await InsertPlaceholderBaselineAsync(store, sourcePaths[index], remoteFiles[index]);
            }

            SyncEngine engine = new(
                new FakeLocalFileScanner(targets),
                new DescendantPathRemoteTreeCrawler(RemoteTree(remoteFiles)),
                files,
                store,
                remoteFilePlaceholderWriter: new IdentifiedPlaceholderWriter(ids));
            string[] changedPaths = [.. sourcePaths, .. targets.Select(static target => target.RelativePath)];
            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    MaximumRemoteDeletesPerRun = maximumRemoteDeletes,
                    Scope = SyncRunScope.ForLocalChangedPaths(changedPaths, sourcePaths),
                });
            return (result, files);
        }
    }
}
