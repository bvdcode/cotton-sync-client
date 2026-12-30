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
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_HandlesMultipleFileDirectoryTypeChangesInOnePass(
            SyncPairMaterializationMode materializationMode)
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
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror => null,
                SyncPairMaterializationMode.WindowsVirtualFiles => new FakeRemoteFilePlaceholderWriter(),
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            FakeLocalFileScanner scanner = new(LocalFile(directoryChildPath, "local child"), LocalFile(fileToDirectoryPath, "local file"));
            scanner.Directories.Add(LocalDirectory(directoryToFilePath));
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                scanner,
                new FakeRemoteTreeCrawler(remoteTree),
                remoteFiles,
                stateStore,
                remoteDirectories: remoteDirectories,
                remoteFilePlaceholderWriter: placeholders);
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

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode));
            string directoryToFileFullPath = Path.Combine(_root, directoryToFilePath.Replace('/', Path.DirectorySeparatorChar));
            string fileToDirectoryFullPath = Path.Combine(_root, fileToDirectoryPath.Replace('/', Path.DirectorySeparatorChar));
            string[] conflictDirectories = Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(fileToDirectoryFullPath), Is.True);
                Assert.That(conflictDirectories, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(conflictDirectories[0], "local.txt")), Is.EqualTo("local child"));
                Assert.That(result.RequiresUserAction, Is.False);
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Conflict));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Downloaded));
            });
            if (materializationMode == SyncPairMaterializationMode.FullMirror)
            {
                Assert.That(await File.ReadAllTextAsync(directoryToFileFullPath), Is.EqualTo("remote file"));
                Assert.That(await File.ReadAllTextAsync(Path.Combine(fileToDirectoryFullPath, "remote.txt")), Is.EqualTo("remote child"));
            }
            else
            {
                Assert.That(placeholders, Is.Not.Null);
                string remoteChildFullPath = Path.Combine(fileToDirectoryFullPath, "remote.txt");
                Assert.That(placeholders!.Requests.Select(request => request.RelativePath), Does.Contain(directoryToFilePath));
                Assert.That(placeholders.Requests.Select(request => request.RelativePath), Does.Contain(remoteChildPath));
                Assert.That(File.Exists(directoryToFileFullPath), Is.False);
                Assert.That(File.Exists(remoteChildFullPath), Is.False);
            }
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_PreservesDataWhenMoveAndTypeChangeOverlap(
            SyncPairMaterializationMode materializationMode)
        {
            const string firstPath = "A/a1";
            const string firstRemotePath = "A/a1mq";
            const string secondPath = "B/b1";
            const string secondLocalPath = "B/b1mq";
            const string firstContent = "first baseline";
            const string secondContent = "second baseline";
            const string firstLocalContent = "first local edit";
            Guid firstFileId = Guid.NewGuid();
            Guid secondFileId = Guid.NewGuid();

            WriteFile(firstPath, firstLocalContent);
            WriteFile(secondLocalPath, secondContent);
            Directory.CreateDirectory(Path.Combine(_root, secondPath.Replace('/', Path.DirectorySeparatorChar)));
            RemoteDirectorySnapshot firstDirectory = RemoteDirectory("A");
            RemoteDirectorySnapshot secondDirectory = RemoteDirectory("B");
            NodeFileManifestDto firstRemoteFile = RemoteFile(firstRemotePath, HashText(firstContent), firstFileId,
                firstContent.Length);
            firstRemoteFile.NodeId = firstDirectory.Node.Id;
            NodeFileManifestDto secondRemoteFile = RemoteFile(secondPath, HashText(secondContent), secondFileId,
                secondContent.Length);
            secondRemoteFile.NodeId = secondDirectory.Node.Id;
            RemoteTreeSnapshot remoteTree = RemoteTree(firstRemoteFile, secondRemoteFile);
            remoteTree.Directories.AddRange([firstDirectory, secondDirectory]);
            FakeLocalFileScanner scanner = new(
                LocalFile(firstPath, firstLocalContent),
                LocalFile(secondLocalPath, secondContent))
            {
                Directories =
                {
                    LocalDirectory("A"),
                    LocalDirectory("B"),
                    LocalDirectory(secondPath),
                },
            };
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.Downloads[firstFileId] = Encoding.UTF8.GetBytes(firstContent);
            remoteFiles.Downloads[secondFileId] = Encoding.UTF8.GetBytes(secondContent);
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror => null,
                SyncPairMaterializationMode.WindowsVirtualFiles => new FakeRemoteFilePlaceholderWriter(),
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            SyncEngine engine = CreateEngine(
                scanner,
                remoteTree,
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: placeholders);
            await InsertDirectoryBaselineAsync(stateStore, "A", firstDirectory.Node);
            await InsertDirectoryBaselineAsync(stateStore, "B", secondDirectory.Node);
            NodeFileManifestDto firstBaseline = RemoteFile(firstPath, HashText(firstContent), firstFileId, firstContent.Length);
            firstBaseline.NodeId = firstDirectory.Node.Id;
            NodeFileManifestDto secondBaseline = RemoteFile(secondPath, HashText(secondContent), secondFileId, secondContent.Length);
            secondBaseline.NodeId = secondDirectory.Node.Id;
            await InsertBaselineAsync(stateStore, firstPath, firstBaseline.ContentHash, firstBaseline, firstContent.Length);
            await InsertBaselineAsync(stateStore, secondPath, secondBaseline.ContentHash, secondBaseline, secondContent.Length);

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode));

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(File.Exists(Path.Combine(_root, firstPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
                Assert.That(File.ReadAllText(Path.Combine(_root, firstRemotePath.Replace('/', Path.DirectorySeparatorChar))),
                    Is.EqualTo(firstLocalContent));
                Assert.That(File.Exists(Path.Combine(_root, secondLocalPath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
                Assert.That(File.ReadAllText(Path.Combine(_root, secondLocalPath.Replace('/', Path.DirectorySeparatorChar))),
                    Is.EqualTo(secondContent));
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath),
                    Is.EquivalentTo(new[] { firstRemotePath, secondLocalPath }));
                Assert.That(remoteFiles.Uploads.Single(upload => upload.RelativePath == firstRemotePath)
                    .ExistingRemoteFile?.Id, Is.EqualTo(firstFileId));
                Assert.That(remoteFiles.Deletes, Is.Empty);
            });
            string secondFullPath = Path.Combine(_root, secondPath.Replace('/', Path.DirectorySeparatorChar));
            if (materializationMode == SyncPairMaterializationMode.FullMirror)
            {
                Assert.That(await File.ReadAllTextAsync(secondFullPath), Is.EqualTo(secondContent));
                Assert.That(Directory.Exists(secondFullPath), Is.False);
            }
            else
            {
                Assert.That(placeholders, Is.Not.Null);
                Assert.That(placeholders!.Requests.Select(request => request.RelativePath), Does.Contain(secondPath));
                Assert.That(File.Exists(secondFullPath), Is.False);
            }
        }
    }
}
