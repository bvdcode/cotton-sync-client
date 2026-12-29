// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_RemoteFolderDeleteWithNewLocalDescendantsKeepsRemoteDeleted()
        {
            const string directoryPath = "directory";
            const string subdirectoryPath = "directory/subdir";
            RemoteDirectorySnapshot directory = RemoteDirectory(directoryPath);
            RemoteDirectorySnapshot subdirectory = RemoteDirectory(subdirectoryPath, directory.Node.Id);
            NodeFileManifestDto[] initialFiles =
            [
                RemoteFile("directory/file1", HashText("file1"), sizeBytes: 5),
                RemoteFile("directory/file2", HashText("file2"), sizeBytes: 5),
                RemoteFile("directory/file3", HashText("file3"), sizeBytes: 5),
                RemoteFile("directory/subdir/fileTxt1.txt", HashText("file1"), sizeBytes: 5),
                RemoteFile("directory/subdir/fileTxt2.txt", HashText("file2"), sizeBytes: 5),
                RemoteFile("directory/subdir/fileTxt3.txt", HashText("file3"), sizeBytes: 5),
            ];
            RemoteTreeSnapshot initial = RemoteTree(initialFiles);
            initial.Directories.AddRange([directory, subdirectory]);
            RemoteTreeSnapshot deleted = EmptyRemoteTree();
            FakeLocalFileScanner scanner = new(
                LocalFile("directory/file1", "file1"),
                LocalFile("directory/file2", "file2"),
                LocalFile("directory/file3", "file3"),
                LocalFile("directory/subdir/fileTxt1.txt", "file1"),
                LocalFile("directory/subdir/fileTxt2.txt", "file2"),
                LocalFile("directory/subdir/fileTxt3.txt", "file3"));
            scanner.Directories.AddRange([LocalDirectory(directoryPath), LocalDirectory(subdirectoryPath)]);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                scanner,
                new FakeRemoteTreeCrawler(initial, deleted),
                remoteFiles,
                stateStore,
                remoteDirectories: remoteDirectories);

            await engine.RunOnceAsync(Pair());

            scanner.Files.Clear();
            scanner.Files.AddRange(
            [
                LocalFile("directory/file4", "file4"),
                LocalFile("directory/subdir/fileTxt4.txt", "file4"),
            ]);
            scanner.Directories.Clear();
            scanner.Directories.AddRange([LocalDirectory(directoryPath), LocalDirectory("directory/subFolder")]);

            SyncRunResult result = await engine.RunOnceAsync(Pair());
            IReadOnlyList<SyncStateEntry> remaining = await stateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(remoteDirectories.Deletes, Is.Empty);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(
                    new[] { "directory/file4", "directory/subdir/fileTxt4.txt" }));
                Assert.That(remaining.Select(entry => entry.RelativePath), Is.EqualTo(
                    new[] { "directory", "directory/file4", "directory/subdir/fileTxt4.txt" }));
            });
        }
    }
}
