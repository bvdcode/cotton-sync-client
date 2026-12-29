// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Models.Enums;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task RunOnceAsync_ConfirmedFolderDeleteRemovesLargePlaceholderSubtreeAndReceivesOtherFiles(bool scoped)
        {
            const string folderPath = "Archive";
            RemoteDirectorySnapshot folder = RemoteDirectory(folderPath);
            RemoteDirectorySnapshot child = RemoteDirectory("Archive/Nested", folder.Node.Id);
            LocalFileSnapshot[] placeholders = Enumerable.Range(0, 101)
                .Select(index => CloudFilesPlaceholderLocal($"Archive/Nested/{index}.bin", 8)).ToArray();
            FakeLocalFileScanner scanner = new(placeholders);
            scanner.Directories.AddRange([LocalDirectory(folderPath), LocalDirectory(child.RelativePath)]);
            SqliteSyncStateStore store = new(_databasePath);
            PlaceholderLocalWriter writer = new(placeholders);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteFilePlaceholderWriter placeholderWriter = new();
            NodeFileManifestDto incoming = RemoteFile("New-model.stl", HashText("model"), sizeBytes: 5);
            SyncEngine engine = new(scanner, new FakeRemoteTreeCrawler(RemoteTree(incoming)), remoteFiles, store,
                localWriter: writer, remoteFilePlaceholderWriter: placeholderWriter);
            await InsertDirectoryBaselineAsync(store, folderPath, folder.Node);
            await InsertDirectoryBaselineAsync(store, child.RelativePath, child.Node);
            foreach (LocalFileSnapshot placeholder in placeholders)
            {
                WriteFile(placeholder.RelativePath, string.Empty);
                NodeFileManifestDto remote = RemoteFile(placeholder.RelativePath, HashText("baseline"), sizeBytes: 8);
                remote.NodeId = child.Node.Id;
                await InsertPlaceholderBaselineAsync(store, placeholder.RelativePath, remote);
            }

            SyncRunOptions options = new()
            {
                RemoteChanges = RemoteChangeFeedSnapshot.FromChanges(
                    [RemoteDeleteChange(1, SyncChangeKind.FolderDeleted, folder.Node.Id, folderPath)]),
            };
            if (scoped)
            {
                options.Scope = SyncRunScope.ForLocalChangedPaths(
                    [folderPath, child.RelativePath, "New-model.stl", .. placeholders.Select(file => file.RelativePath)]);
            }

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), options);
            IReadOnlyList<SyncStateEntry> remaining = await store.LoadPairEntriesAsync("pair-a").ToListAsync();

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(result.HasDeferredLocalPaths, Is.False);
                Assert.That(writer.DeleteCalls, Is.EqualTo(101));
                Assert.That(Directory.Exists(Path.Combine(_root, folderPath)), Is.False);
                Assert.That(remaining.Select(entry => entry.RelativePath), Is.EqualTo(new[] { "New-model.stl" }));
                Assert.That(placeholderWriter.Requests.Select(request => request.RelativePath), Is.EqualTo(new[] { "New-model.stl" }));
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(remoteFiles.Uploads, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_ConfirmedVirtualFolderDeleteRemovesOnlineOnlyAndHydratedChildrenAndKeepsSibling()
        {
            const string folderPath = "Library";
            const string onlineOnlyPath = "Library/online.txt";
            const string hydratedPath = "Library/downloaded.txt";
            const string siblingPath = "keep.txt";
            RemoteDirectorySnapshot folder = RemoteDirectory(folderPath);
            NodeFileManifestDto onlineOnlyRemote = RemoteFile(onlineOnlyPath, HashText("online"), sizeBytes: 6);
            onlineOnlyRemote.NodeId = folder.Node.Id;
            NodeFileManifestDto hydratedRemote = RemoteFile(hydratedPath, HashText("downloaded"), sizeBytes: 9);
            hydratedRemote.NodeId = folder.Node.Id;
            NodeFileManifestDto siblingRemote = RemoteFile(siblingPath, HashText("keep"), sizeBytes: 4);
            LocalFileSnapshot onlineOnlyLocal = CloudFilesPlaceholderLocal(onlineOnlyPath, onlineOnlyRemote.SizeBytes);
            LocalFileSnapshot hydratedLocal = LocalFile(hydratedPath, "downloaded");
            LocalFileSnapshot siblingLocal = LocalFile(siblingPath, "keep");
            WriteFile(onlineOnlyPath, string.Empty);
            WriteFile(hydratedPath, "downloaded");
            WriteFile(siblingPath, "keep");
            FakeLocalFileScanner scanner = new(onlineOnlyLocal, hydratedLocal, siblingLocal)
            {
                Directories =
                {
                    LocalDirectory(folderPath),
                },
            };
            RemoteTreeSnapshot remoteTree = RemoteTree(siblingRemote);
            SqliteSyncStateStore store = new(_databasePath);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            SyncEngine engine = new(
                scanner,
                new FakeRemoteTreeCrawler(remoteTree),
                remoteFiles,
                store,
                localWriter: new MixedLocalWriter(onlineOnlyLocal),
                remoteDirectories: remoteDirectories);
            await InsertDirectoryBaselineAsync(store, folderPath, folder.Node);
            await InsertPlaceholderBaselineAsync(store, onlineOnlyPath, onlineOnlyRemote);
            await InsertBaselineAsync(store, hydratedPath, hydratedLocal.ContentHash, hydratedRemote);
            await InsertBaselineAsync(store, siblingPath, siblingLocal.ContentHash, siblingRemote);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    RemoteChanges = RemoteChangeFeedSnapshot.FromChanges(
                        [RemoteDeleteChange(1, SyncChangeKind.FolderDeleted, folder.Node.Id, folderPath)]),
                });

            IReadOnlyList<SyncStateEntry> remaining = await store.LoadPairEntriesAsync("pair-a").ToListAsync();
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(Directory.Exists(Path.Combine(_root, folderPath)), Is.False);
                Assert.That(File.Exists(Path.Combine(_root, siblingPath)), Is.True);
                Assert.That(File.ReadAllText(Path.Combine(_root, siblingPath)), Is.EqualTo("keep"));
                Assert.That(remaining.Select(entry => entry.RelativePath), Is.EqualTo(new[] { siblingPath }));
            });
        }

        [Test]
        public async Task RunOnceAsync_UnconfirmedRemoteAbsenceCountsOnlineOnlyFilesInDeleteGuard()
        {
            LocalFileSnapshot[] placeholders = Enumerable.Range(0, 101)
                .Select(index => CloudFilesPlaceholderLocal($"file-{index}.bin", 8)).ToArray();
            FakeRemoteFileSynchronizer remoteFiles = new();
            SyncEngine engine = CreateEngine(new FakeLocalFileScanner(placeholders), EmptyRemoteTree(), remoteFiles,
                out SqliteSyncStateStore store);
            foreach (LocalFileSnapshot placeholder in placeholders)
            {
                WriteFile(placeholder.RelativePath, string.Empty);
                await InsertPlaceholderBaselineAsync(store, placeholder.RelativePath,
                    RemoteFile(placeholder.RelativePath, HashText("baseline"), sizeBytes: 8));
            }

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { AllowInitialVirtualFilesStreaming = false });
            IReadOnlyList<SyncStateEntry> remaining = await store.LoadPairEntriesAsync("pair-a").ToListAsync();

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.True);
                Assert.That(result.ActionRequiredMessage, Does.Contain("101 pending deletes exceed limit 100"));
                Assert.That(remaining, Has.Count.EqualTo(101));
                Assert.That(placeholders.All(file => File.Exists(file.FullPath)), Is.True);
                Assert.That(result.Activities.All(activity => activity.Kind == SyncActivityKind.Skipped), Is.True);
            });
        }

        [Test]
        public async Task RunOnceAsync_AllTrackedFilesDeletedLocallyRequiresApprovedRemoteDeletePlan()
        {
            string[] relativePaths = ["Books/one.txt", "Books/two.txt", "Music/track.mp3"];
            NodeFileManifestDto[] remoteFiles = relativePaths
                .Select(path => RemoteFile(path, HashText(path), sizeBytes: path.Length))
                .ToArray();
            FakeRemoteFileSynchronizer synchronizer = new();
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

            SyncRunOptions blockedOptions = new() { MaximumRemoteDeletesPerRun = 1 };
            SyncRunResult blocked = await engine.RunOnceAsync(Pair(), blockedOptions);
            const string marker = "Plan fingerprint ";
            string[] fingerprints = blocked.Activities
                .Select(activity => activity.Details)
                .Where(value => value is not null && value.Contains(marker, StringComparison.Ordinal))
                .Select(value => value!.Substring(value.IndexOf(marker, StringComparison.Ordinal) + marker.Length, 64))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            Assert.That(fingerprints, Has.Length.EqualTo(1));
            string fingerprint = fingerprints[0];

            SyncRunResult approved = await engine.RunOnceAsync(Pair(), new SyncRunOptions
            {
                MaximumRemoteDeletesPerRun = 1,
                ApprovedRemoteDeletePlan = new RemoteDeletePlanApproval(relativePaths.Length, fingerprint),
            });

            IReadOnlyList<SyncStateEntry> remaining = await stateStore.LoadPairEntriesAsync("pair-a").ToListAsync();
            Assert.Multiple(() =>
            {
                Assert.That(blocked.RequiresUserAction, Is.True);
                Assert.That(synchronizer.Deletes, Has.Count.EqualTo(relativePaths.Length));
                Assert.That(approved.RequiresUserAction, Is.False);
                Assert.That(approved.Activities.Select(activity => activity.Kind),
                    Is.All.EqualTo(SyncActivityKind.DeletedRemote));
                Assert.That(remaining, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_MetadataOnlyChangeIsExcludedFromAllFilesDeletionPlan()
        {
            const string changedPath = "Books/kept.txt";
            string[] missingPaths = ["Books/removed-one.txt", "Music/removed-two.mp3"];
            string[] relativePaths = [changedPath, .. missingPaths];
            DateTime changedTimestamp = new(2026, 6, 2, 16, 0, 0, DateTimeKind.Utc);
            LocalFileSnapshot changedLocal = LocalFile(changedPath, "kept-content");
            changedLocal.LastWriteUtc = changedTimestamp;
            NodeFileManifestDto[] remoteFiles = relativePaths
                .Select(path => RemoteFile(path, HashText(path == changedPath ? "kept-content" : path),
                    sizeBytes: path.Length))
                .ToArray();
            FakeRemoteFileSynchronizer synchronizer = new();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(changedLocal),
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
            string[] fingerprints = blocked.Activities
                .Select(activity => activity.Details)
                .Where(value => value is not null && value.Contains(marker, StringComparison.Ordinal))
                .Select(value => value!.Substring(value.IndexOf(marker, StringComparison.Ordinal) + marker.Length, 64))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            Assert.That(fingerprints, Has.Length.EqualTo(1));

            SyncRunResult approved = await engine.RunOnceAsync(Pair(), new SyncRunOptions
            {
                MaximumRemoteDeletesPerRun = 1,
                ApprovedRemoteDeletePlan = new RemoteDeletePlanApproval(2, fingerprints[0]),
            });

            SyncStateEntry? changedEntry = await stateStore.GetAsync("pair-a", changedPath);
            Assert.Multiple(() =>
            {
                Assert.That(blocked.RequiresUserAction, Is.True);
                Assert.That(synchronizer.Deletes.Select(delete => delete.NodeFileId),
                    Is.EquivalentTo(remoteFiles.Where(file => missingPaths.Contains(file.Metadata["relativePath"])).Select(file => file.Id)));
                Assert.That(approved.RequiresUserAction, Is.False);
                Assert.That(changedEntry, Is.Not.Null);
                Assert.That(changedEntry!.LocalLastWriteUtc, Is.EqualTo(changedTimestamp));
                Assert.That(changedEntry.RemoteFileId, Is.EqualTo(remoteFiles[0].Id));
            });
        }

        [Test]
        public async Task RunOnceAsync_ConfirmedDeletesPreserveLocalEditsAndDoNotAuthorizeOtherMissingFiles()
        {
            string[] paths = ["confirmed-a.txt", "confirmed-b.txt", "modified.txt", "unconfirmed-a.txt", "unconfirmed-b.txt"];
            List<LocalFileSnapshot> localFiles = [];
            List<SyncChangeDto> changes = [];
            FakeRemoteFileSynchronizer remoteFiles = new();
            SqliteSyncStateStore store = new(_databasePath);
            for (int index = 0; index < paths.Length; index++)
            {
                string path = paths[index];
                string content = path == "modified.txt" ? "local edit" : "baseline";
                WriteFile(path, content);
                localFiles.Add(LocalFile(path, content));
                NodeFileManifestDto remote = RemoteFile(path, HashText("baseline"), sizeBytes: 8);
                await InsertBaselineAsync(store, path, HashText("baseline"), remote);
                if (index < 3)
                {
                    changes.Add(RemoteDeleteChange(index + 1, SyncChangeKind.FileDeleted, remote.Id, path));
                }
            }
            SyncEngine engine = new(new FakeLocalFileScanner([.. localFiles]),
                new FakeRemoteTreeCrawler(EmptyRemoteTree()), remoteFiles, store);

            SyncRunResult result = await engine.RunOnceAsync(Pair(), new SyncRunOptions
            {
                MaximumLocalDeletesPerRun = 1,
                RemoteChanges = RemoteChangeFeedSnapshot.FromChanges(changes),
            });

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.True);
                Assert.That(result.ActionRequiredMessage, Does.Contain("2 pending deletes exceed limit 1"));
                Assert.That(File.Exists(Path.Combine(_root, paths[0])), Is.False);
                Assert.That(File.Exists(Path.Combine(_root, paths[1])), Is.False);
                Assert.That(File.ReadAllText(Path.Combine(_root, paths[2])), Is.EqualTo("local edit"));
                Assert.That(File.Exists(Path.Combine(_root, paths[3])), Is.True);
                Assert.That(File.Exists(Path.Combine(_root, paths[4])), Is.True);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { "modified.txt" }));
                Assert.That(remoteFiles.Deletes, Is.Empty);
            });
        }

        private SyncChangeDto RemoteDeleteChange(long cursor, SyncChangeKind kind, Guid itemId, string name)
        {
            return new SyncChangeDto
            {
                Id = cursor,
                Kind = kind,
                ItemId = itemId,
                ParentNodeId = _remoteRootNodeId,
                LayoutId = Guid.NewGuid(),
                Name = name,
                CreatedAt = DateTime.UtcNow,
            };
        }
    }
}
