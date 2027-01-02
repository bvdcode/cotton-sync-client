// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesAddsRemoteFileToExistingFolderWithoutHydrating()
        {
            const string directoryPath = "Projects";
            const string filePath = "Projects/new-file.txt";
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory(directoryPath);
            NodeFileManifestDto remoteFile = RemoteFile(filePath, HashText("server-content"), sizeBytes: 14);
            remoteFile.NodeId = remoteDirectory.Node.Id;
            RemoteTreeSnapshot remoteTree = RemoteTree(remoteFile);
            remoteTree.Directories.Add(remoteDirectory);
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(directoryPath));
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteFilePlaceholderWriter placeholderWriter = new();
            SyncEngine engine = CreateEngine(
                scanner,
                remoteTree,
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: placeholderWriter);
            await InsertDirectoryBaselineAsync(stateStore, directoryPath, remoteDirectory.Node);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", filePath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(placeholderWriter.Requests.Select(request => request.RelativePath), Is.EqualTo(new[] { filePath }));
                Assert.That(entry?.RemoteFileId, Is.EqualTo(remoteFile.Id));
                Assert.That(entry?.PlaceholderHydrationState, Is.EqualTo(SyncPlaceholderHydrationState.RemoteOnly));
                Assert.That(result.RequiresUserAction, Is.False);
            });
        }

        [Test]
        public async Task RunOnceAsync_FilledFolderIsMovedIn_UploadsItsContents()
        {
            WriteFile("Photos/beach.txt", "beach");
            WriteFile("Photos/Trip/city.txt", "city");
            FakeRemoteFileSynchronizer files = new();
            FakeRemoteDirectorySynchronizer directories = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(RemoteTree()), files,
                new SqliteSyncStateStore(_databasePath), remoteDirectories: directories,
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(new Dictionary<string, Guid>()));

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(["Photos"]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(directories.Creates.Select(folder => folder.Name), Is.EquivalentTo(new[] { "Photos", "Trip" }));
                Assert.That(files.Uploads.Select(upload => upload.RelativePath),
                    Is.EquivalentTo(new[] { "Photos/beach.txt", "Photos/Trip/city.txt" }));
            });
        }

        [Test]
        public async Task RunOnceAsync_UnmarkedFolderIsMoved_MovesItsFilesInTheCloud()
        {
            WriteFile("Archive/Notes/plan.txt", "plan");
            WriteFile("Archive/Photos/beach.txt", "beach");
            RemoteDirectorySnapshot source = RemoteDirectory("Drafts");
            RemoteDirectorySnapshot archive = RemoteDirectory("Archive");
            NodeFileManifestDto file = RemoteFile("Drafts/plan.txt", HashText("plan"), sizeBytes: 4);
            file.NodeId = source.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.Add(source);
            tree.Directories.Add(archive);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertDirectoryBaselineAsync(store, "Drafts", source.Node);
            await InsertDirectoryBaselineAsync(store, "Archive", archive.Node);
            await InsertBaselineAsync(store, "Drafts/plan.txt", file.ContentHash, file, 4);
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new LocalFileScanner(), new DescendantPathRemoteTreeCrawler(tree), files, store,
                remoteDirectories: new FakeRemoteDirectorySynchronizer(),
                remoteFilePlaceholderWriter: new DirectoryIdentityPlaceholderWriter(new Dictionary<string, Guid>()));

            await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths(["Drafts", "Archive/Notes", "Archive/Photos"], ["Drafts"]),
            });

            Assert.Multiple(() =>
            {
                Assert.That(files.Moves.Select(move => move.RelativePath), Is.EqualTo(new[] { "Archive/Notes/plan.txt" }));
                Assert.That(files.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { "Archive/Photos/beach.txt" }));
                Assert.That(files.Deletes, Is.Empty);
            });
        }
    }
}
