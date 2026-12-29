// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_HandlesMultipleFileDirectoryTypeChangesInOnePass()
        {
            const string directoryToFilePath = "Shared/directory-to-file";
            const string directoryChildPath = directoryToFilePath + "/local.txt";
            const string fileToDirectoryPath = "Shared/file-to-directory";
            const string remoteChildPath = fileToDirectoryPath + "/remote.txt";

            WriteFile(directoryChildPath, "local child");
            WriteFile(fileToDirectoryPath, "local file");

            RemoteDirectorySnapshot previousDirectory = RemoteDirectory(directoryToFilePath);
            NodeFileManifestDto previousDirectoryChild = RemoteFile(
                directoryChildPath,
                HashText("local child"),
                sizeBytes: Encoding.UTF8.GetByteCount("local child"));
            previousDirectoryChild.NodeId = previousDirectory.Node.Id;
            NodeFileManifestDto previousFile = RemoteFile(
                fileToDirectoryPath,
                HashText("baseline file"),
                sizeBytes: Encoding.UTF8.GetByteCount("baseline file"));

            NodeFileManifestDto currentFile = RemoteFile(
                directoryToFilePath,
                HashText("remote file"),
                sizeBytes: Encoding.UTF8.GetByteCount("remote file"));
            RemoteDirectorySnapshot currentDirectory = RemoteDirectory(fileToDirectoryPath);
            NodeFileManifestDto currentChild = RemoteFile(
                remoteChildPath,
                HashText("remote child"),
                sizeBytes: Encoding.UTF8.GetByteCount("remote child"));
            currentChild.NodeId = currentDirectory.Node.Id;

            RemoteTreeSnapshot remoteTree = RemoteTree(currentFile, currentChild);
            remoteTree.Directories.Add(currentDirectory);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads =
                {
                    [currentFile.Id] = Encoding.UTF8.GetBytes("remote file"),
                    [currentChild.Id] = Encoding.UTF8.GetBytes("remote child"),
                },
            };
            FakeRemoteDirectorySynchronizer remoteDirectories = new();
            FakeLocalFileScanner scanner = new(LocalFile(directoryChildPath, "local child"), LocalFile(fileToDirectoryPath, "local file"));
            scanner.Directories.Add(LocalDirectory(directoryToFilePath));
            SyncEngine engine = CreateEngine(
                scanner,
                remoteTree,
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteDirectories);
            await InsertDirectoryBaselineAsync(stateStore, directoryToFilePath, previousDirectory.Node);
            await InsertBaselineAsync(
                stateStore,
                directoryChildPath,
                previousDirectoryChild.ContentHash,
                previousDirectoryChild,
                previousDirectoryChild.SizeBytes);
            await InsertBaselineAsync(
                stateStore,
                fileToDirectoryPath,
                previousFile.ContentHash,
                previousFile,
                previousFile.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string directoryToFileFullPath = Path.Combine(_root, directoryToFilePath.Replace('/', Path.DirectorySeparatorChar));
            string fileToDirectoryFullPath = Path.Combine(_root, fileToDirectoryPath.Replace('/', Path.DirectorySeparatorChar));
            string[] conflictDirectories = Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(directoryToFileFullPath), Is.EqualTo("remote file"));
                Assert.That(Directory.Exists(fileToDirectoryFullPath), Is.True);
                Assert.That(File.ReadAllText(Path.Combine(fileToDirectoryFullPath, "remote.txt")), Is.EqualTo("remote child"));
                Assert.That(conflictDirectories, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(conflictDirectories[0], "local.txt")), Is.EqualTo("local child"));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Conflict));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Downloaded));
            });
        }
    }
}
