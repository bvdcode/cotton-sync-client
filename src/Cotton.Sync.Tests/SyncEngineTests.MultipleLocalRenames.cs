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
        [TestCase(false, SyncPairMaterializationMode.FullMirror)]
        [TestCase(true, SyncPairMaterializationMode.FullMirror)]
        [TestCase(false, SyncPairMaterializationMode.WindowsVirtualFiles)]
        [TestCase(true, SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_ProcessesMultipleLocalRenamesWithoutLosingRemoteIdentity(
            bool fullReconcile, SyncPairMaterializationMode materializationMode)
        {
            const string firstSourcePath = "Inbox/first.txt";
            const string firstTargetPath = "Archive/first.txt";
            const string secondSourcePath = "Inbox/second.txt";
            const string secondTargetPath = "Archive/second.txt";
            const string firstContent = "first content";
            const string secondContent = "second content";
            WriteFile(firstTargetPath, firstContent);
            WriteFile(secondTargetPath, secondContent);
            LocalFileSnapshot firstLocal = LocalFile(firstTargetPath, firstContent);
            LocalFileSnapshot secondLocal = LocalFile(secondTargetPath, secondContent);
            NodeFileManifestDto firstRemote = RemoteFile(firstSourcePath, firstLocal.ContentHash);
            NodeFileManifestDto secondRemote = RemoteFile(secondSourcePath, secondLocal.ContentHash);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(firstLocal, secondLocal),
                RemoteTree(firstRemote, secondRemote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, firstSourcePath, firstRemote.ContentHash, firstRemote, firstLocal.SizeBytes);
            await InsertBaselineAsync(stateStore, secondSourcePath, secondRemote.ContentHash, secondRemote, secondLocal.SizeBytes);

            LocalPathRename[] renames =
            [
                new LocalPathRename(firstSourcePath, firstTargetPath),
                new LocalPathRename(secondSourcePath, secondTargetPath),
            ];
            SyncRunOptions options = new()
            {
                Scope = SyncRunScope.ForLocalChangedPaths(
                    [firstSourcePath, firstTargetPath, secondSourcePath, secondTargetPath],
                    [],
                    renames),
            };
            if (fullReconcile)
            {
                options.Scope = SyncRunScope.ForFull(renames);
            }

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode), options);

            SyncActivityKind[] expectedActivities = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror =>
                [SyncActivityKind.Moved, SyncActivityKind.Moved],
                SyncPairMaterializationMode.WindowsVirtualFiles =>
                [SyncActivityKind.Moved, SyncActivityKind.Moved,
                    SyncActivityKind.Converged, SyncActivityKind.Converged],
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };

            SyncStateEntry? firstState = await stateStore.GetAsync("pair-a", firstTargetPath);
            SyncStateEntry? secondState = await stateStore.GetAsync("pair-a", secondTargetPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves.Select(move => move.RelativePath),
                    Is.EqualTo(new[] { firstTargetPath, secondTargetPath }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(firstState?.RemoteFileId, Is.EqualTo(firstRemote.Id));
                Assert.That(secondState?.RemoteFileId, Is.EqualTo(secondRemote.Id));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(expectedActivities));
            });
            Assert.That(await stateStore.GetAsync("pair-a", firstSourcePath), Is.Null);
            Assert.That(await stateStore.GetAsync("pair-a", secondSourcePath), Is.Null);
        }
    }
}
