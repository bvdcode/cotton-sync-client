// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_FollowsMultipleRemoteFileMovesByStableIds(
            SyncPairMaterializationMode materializationMode)
        {
            const string firstSourcePath = "Inbox/first.txt";
            const string firstTargetPath = "Archive/first.txt";
            const string secondSourcePath = "Inbox/second.txt";
            const string secondTargetPath = "Archive/second.txt";
            const string firstContent = "first content";
            const string secondContent = "second content";
            WriteFile(firstSourcePath, firstContent);
            WriteFile(secondSourcePath, secondContent);
            LocalFileSnapshot firstLocal = LocalFile(firstSourcePath, firstContent);
            LocalFileSnapshot secondLocal = LocalFile(secondSourcePath, secondContent);
            Guid firstId = Guid.NewGuid();
            Guid secondId = Guid.NewGuid();
            NodeFileManifestDto firstRemote = RemoteFile(
                firstTargetPath, firstLocal.ContentHash, firstId, firstLocal.SizeBytes);
            NodeFileManifestDto secondRemote = RemoteFile(
                secondTargetPath, secondLocal.ContentHash, secondId, secondLocal.SizeBytes);
            RemoteTreeSnapshot remoteTree = RemoteTree(firstRemote, secondRemote);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[firstId] = System.Text.Encoding.UTF8.GetBytes(firstContent);
            remoteFiles.Downloads[secondId] = System.Text.Encoding.UTF8.GetBytes(secondContent);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(firstLocal, secondLocal),
                remoteTree,
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(
                stateStore,
                firstSourcePath,
                firstLocal.ContentHash,
                RemoteFile(firstSourcePath, firstLocal.ContentHash, firstId, firstLocal.SizeBytes),
                firstLocal.SizeBytes);
            await InsertBaselineAsync(
                stateStore,
                secondSourcePath,
                secondLocal.ContentHash,
                RemoteFile(secondSourcePath, secondLocal.ContentHash, secondId, secondLocal.SizeBytes),
                secondLocal.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode));

            IReadOnlyList<SyncStateEntry> state = await stateStore.LoadPairAsync("pair-a");
            SyncActivityKind[] expectedActivities = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror =>
                [SyncActivityKind.Moved, SyncActivityKind.Moved],
                SyncPairMaterializationMode.WindowsVirtualFiles =>
                [SyncActivityKind.Moved, SyncActivityKind.Moved,
                    SyncActivityKind.Converged, SyncActivityKind.Converged],
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(_root, firstSourcePath)), Is.False);
                Assert.That(File.Exists(Path.Combine(_root, secondSourcePath)), Is.False);
                Assert.That(File.ReadAllText(Path.Combine(_root, firstTargetPath)), Is.EqualTo(firstContent));
                Assert.That(File.ReadAllText(Path.Combine(_root, secondTargetPath)), Is.EqualTo(secondContent));
                Assert.That(state.Select(entry => entry.RelativePath), Is.EquivalentTo(
                    new[] { firstTargetPath, secondTargetPath }));
                Assert.That(state.Single(entry => entry.RelativePath == firstTargetPath).RemoteFileId,
                    Is.EqualTo(firstId));
                Assert.That(state.Single(entry => entry.RelativePath == secondTargetPath).RemoteFileId,
                    Is.EqualTo(secondId));
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(expectedActivities));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_UploadsLocalEditAfterRemoteFileMove()
        {
            const string sourcePath = "Inbox/edited.txt";
            const string targetPath = "Archive/edited.txt";
            const string baselineContent = "baseline";
            const string editedContent = "local edit";
            WriteFile(sourcePath, editedContent);
            LocalFileSnapshot local = LocalFile(sourcePath, editedContent);
            Guid remoteId = Guid.NewGuid();
            NodeFileManifestDto remote = RemoteFile(targetPath, HashText(baselineContent), remoteId, baselineContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(
                sourcePath,
                HashText(baselineContent),
                remoteId,
                baselineContent.Length);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(_root, sourcePath)), Is.False);
                Assert.That(File.ReadAllText(Path.Combine(_root, targetPath)), Is.EqualTo(editedContent));
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { targetPath }));
                Assert.That(remoteFiles.Uploads.Single().ExistingRemoteFile?.Id, Is.EqualTo(remoteId));
                Assert.That(state?.RelativePath, Is.EqualTo(targetPath));
                Assert.That(state?.RemoteFileId, Is.EqualTo(remoteId));
                Assert.That(state?.LocalContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(result.Activities.Select(activity => activity.Kind),
                    Is.EqualTo(new[] { SyncActivityKind.Moved, SyncActivityKind.Uploaded }));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_ConvergesWhenLocalAndRemoteRenameToSamePath()
        {
            const string sourcePath = "Docs/original.txt";
            const string targetPath = "Docs/renamed.txt";
            const string content = "same rename";
            WriteFile(targetPath, content);
            LocalFileSnapshot local = LocalFile(targetPath, content);
            Guid remoteId = Guid.NewGuid();
            NodeFileManifestDto remote = RemoteFile(targetPath, local.ContentHash, remoteId, local.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(sourcePath, local.ContentHash, remoteId, local.SizeBytes);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [sourcePath, targetPath],
                        [],
                        [new LocalPathRename(sourcePath, targetPath)]),
                });

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", targetPath);
            SyncStateEntry? sourceState = await stateStore.GetAsync("pair-a", sourcePath);
            Assert.Multiple(() =>
            {
                Assert.That(state?.RemoteFileId, Is.EqualTo(remoteId));
                Assert.That(sourceState, Is.Null);
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.Activities.Select(activity => activity.Kind),
                    Is.Not.Contains(SyncActivityKind.Conflict));
            });
        }

        [Test]
        public async Task RunOnceAsync_PreservesBothFilesWhenLocalAndRemoteRenamesDiverge()
        {
            const string sourcePath = "Docs/original.txt";
            const string localTargetPath = "Local/renamed.txt";
            const string remoteTargetPath = "Remote/renamed.txt";
            const string baselineContent = "baseline";
            const string localContent = "local edit";
            Guid remoteId = Guid.NewGuid();
            WriteFile(localTargetPath, localContent);
            LocalFileSnapshot local = LocalFile(localTargetPath, localContent);
            NodeFileManifestDto remote = RemoteFile(
                remoteTargetPath,
                HashText(baselineContent),
                remoteId,
                baselineContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteId] = System.Text.Encoding.UTF8.GetBytes(baselineContent);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(
                sourcePath,
                remote.ContentHash,
                remoteId,
                remote.SizeBytes);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForLocalChangedPaths(
                        [sourcePath, localTargetPath, remoteTargetPath],
                        [],
                        [new LocalPathRename(sourcePath, localTargetPath)]),
                });

            SyncStateEntry? localState = await stateStore.GetAsync("pair-a", localTargetPath);
            SyncStateEntry? remoteState = await stateStore.GetAsync("pair-a", remoteTargetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, localTargetPath)), Is.EqualTo(localContent));
                Assert.That(File.ReadAllText(Path.Combine(_root, remoteTargetPath)), Is.EqualTo(baselineContent));
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { localTargetPath }));
                Assert.That(remoteFiles.Uploads.Single().ExistingRemoteFile, Is.Null);
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteId }));
                Assert.That(localState, Is.Not.Null);
                Assert.That(localState!.RemoteFileId, Is.Not.EqualTo(remoteId));
                Assert.That(remoteState, Is.Not.Null);
                Assert.That(remoteState!.RemoteFileId, Is.EqualTo(remoteId));
                Assert.That(result.RequiresUserAction, Is.False);
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
        }

        [Test]
        public async Task RunOnceAsync_RemoteMoveWithRemoteEditCreatesConflictAtNewPath()
        {
            const string sourcePath = "Docs/original.txt";
            const string targetPath = "Archive/renamed.txt";
            const string baselineContent = "baseline";
            const string localContent = "local edit";
            const string remoteContent = "remote edit";
            Guid remoteId = Guid.NewGuid();
            WriteFile(sourcePath, localContent);
            LocalFileSnapshot local = LocalFile(sourcePath, localContent);
            NodeFileManifestDto remote = RemoteFile(
                targetPath,
                HashText(remoteContent),
                remoteId,
                remoteContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteId] = System.Text.Encoding.UTF8.GetBytes(remoteContent);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(
                sourcePath,
                HashText(baselineContent),
                remoteId,
                baselineContent.Length);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string[] conflicts = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            SyncStateEntry? state = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, targetPath)), Is.EqualTo(remoteContent));
                Assert.That(conflicts, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflicts.Single()), Is.EqualTo(localContent));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(result.Activities.Select(activity => activity.Kind),
                    Is.EqualTo(new[] { SyncActivityKind.Moved, SyncActivityKind.Conflict }));
                Assert.That(state, Is.Not.Null);
                Assert.That(state!.RemoteFileId, Is.EqualTo(remoteId));
                Assert.That(state.RemoteContentHash, Is.EqualTo(remote.ContentHash));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
        }

        [Test]
        public async Task RunOnceAsync_RemoteMoveWithRemoteEditDownloadsWhenLocalIsUnchanged()
        {
            const string sourcePath = "Docs/original.txt";
            const string targetPath = "Archive/renamed.txt";
            const string baselineContent = "baseline";
            const string remoteContent = "remote edit";
            Guid remoteId = Guid.NewGuid();
            WriteFile(sourcePath, baselineContent);
            LocalFileSnapshot local = LocalFile(sourcePath, baselineContent);
            NodeFileManifestDto remote = RemoteFile(
                targetPath,
                HashText(remoteContent),
                remoteId,
                remoteContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteId] = System.Text.Encoding.UTF8.GetBytes(remoteContent);
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(
                sourcePath,
                HashText(baselineContent),
                remoteId,
                baselineContent.Length);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, targetPath)), Is.EqualTo(remoteContent));
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteId }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(state, Is.Not.Null);
                Assert.That(state!.RemoteFileId, Is.EqualTo(remoteId));
                Assert.That(state.RemoteContentHash, Is.EqualTo(remote.ContentHash));
                Assert.That(state.LocalContentHash, Is.EqualTo(remote.ContentHash));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
        }

        [Test]
        public async Task RunOnceAsync_RemoteMoveIntoLocalDirectoryPreservesDirectoryConflict()
        {
            const string sourcePath = "Inbox/item";
            const string targetPath = "Archive/item";
            const string localContent = "local file";
            const string remoteContent = "remote file";
            Guid remoteId = Guid.NewGuid();
            WriteFile(sourcePath, localContent);
            string targetDirectoryPath = Path.Combine(_root, targetPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(targetDirectoryPath);
            await File.WriteAllTextAsync(Path.Combine(targetDirectoryPath, "local-child.txt"), "local child");
            LocalFileSnapshot local = LocalFile(sourcePath, localContent);
            NodeFileManifestDto remote = RemoteFile(
                targetPath,
                HashText(remoteContent),
                remoteId,
                remoteContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[remoteId] = System.Text.Encoding.UTF8.GetBytes(remoteContent);
            FakeLocalFileScanner scanner = new(local);
            scanner.Directories.Add(LocalDirectory(targetPath));
            SyncEngine engine = CreateEngine(scanner, RemoteTree(remote), remoteFiles,
                out SqliteSyncStateStore stateStore, new FakeRemoteDirectorySynchronizer());
            NodeFileManifestDto baseline = RemoteFile(sourcePath, HashText(localContent), remoteId, local.SizeBytes);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);
            RemoteDirectorySnapshot targetBaselineDirectory = RemoteDirectory(targetPath);
            await InsertDirectoryBaselineAsync(stateStore, targetPath, targetBaselineDirectory.Node);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string[] conflicts = Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            SyncStateEntry? state = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, targetPath)), Is.EqualTo(remoteContent));
                Assert.That(conflicts, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(conflicts.Single(), "local-child.txt")), Is.EqualTo("local child"));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(state?.RemoteFileId, Is.EqualTo(remoteId));
                Assert.That(state?.Kind, Is.EqualTo(SyncEntryKind.File));
                Assert.That(remoteFiles.DownloadCalls, Is.EqualTo(new[] { remoteId }));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
        }

        [Test]
        public async Task RunOnceAsync_RemoteMoveIntoEmptyLocalDirectoryReplacesDirectory()
        {
            const string sourcePath = "Inbox/item";
            const string targetPath = "Archive/item";
            const string content = "same content";
            Guid remoteId = Guid.NewGuid();
            WriteFile(sourcePath, content);
            Directory.CreateDirectory(Path.Combine(_root, targetPath.Replace('/', Path.DirectorySeparatorChar)));
            LocalFileSnapshot local = LocalFile(sourcePath, content);
            NodeFileManifestDto remote = RemoteFile(targetPath, HashText(content), remoteId, content.Length);
            FakeLocalFileScanner scanner = new(local);
            scanner.Directories.Add(LocalDirectory(targetPath));
            SyncEngine engine = CreateEngine(scanner, RemoteTree(remote), new FakeRemoteFileSynchronizer(),
                out SqliteSyncStateStore stateStore);
            NodeFileManifestDto baseline = RemoteFile(sourcePath, local.ContentHash, remoteId, local.SizeBytes);
            await InsertBaselineAsync(stateStore, sourcePath, baseline.ContentHash, baseline, baseline.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? state = await stateStore.GetAsync("pair-a", targetPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, targetPath)), Is.EqualTo(content));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Moved }));
                Assert.That(state?.RemoteFileId, Is.EqualTo(remoteId));
            });
            Assert.That(await stateStore.GetAsync("pair-a", sourcePath), Is.Null);
        }

    }
}
