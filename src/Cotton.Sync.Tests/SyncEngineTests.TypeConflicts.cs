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
        public async Task RunOnceAsync_RemoteFileReplacesEmptyLocalDirectory(
            SyncPairMaterializationMode materializationMode)
        {
            const string relativePath = "Shared/item";
            string directoryPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directoryPath);
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror => null,
                SyncPairMaterializationMode.WindowsVirtualFiles => new FakeRemoteFilePlaceholderWriter(),
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(relativePath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: placeholders);

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode));

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.File));
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories), Is.Empty);
            });
            string fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (materializationMode == SyncPairMaterializationMode.FullMirror)
            {
                Assert.That(File.ReadAllText(fullPath), Is.EqualTo("remote"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Downloaded }));
            }
            else
            {
                Assert.That(placeholders, Is.Not.Null);
                Assert.That(placeholders!.Requests.Select(request => request.RelativePath), Does.Contain(relativePath));
                Assert.That(File.Exists(fullPath), Is.False);
            }
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteFilePreservesNonEmptyLocalDirectoryAsConflict(
            SyncPairMaterializationMode materializationMode)
        {
            const string relativePath = "Shared/item";
            string directoryPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directoryPath);
            File.WriteAllText(Path.Combine(directoryPath, "local.txt"), "local");
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror => null,
                SyncPairMaterializationMode.WindowsVirtualFiles => new FakeRemoteFilePlaceholderWriter(),
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(relativePath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: placeholders);

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode));

            string[] conflictDirectories = Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(conflictDirectories, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(conflictDirectories[0], "local.txt")), Is.EqualTo("local"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Conflict));
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.File));
            });
            string fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (materializationMode == SyncPairMaterializationMode.FullMirror)
            {
                Assert.That(File.ReadAllText(fullPath), Is.EqualTo("remote"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Downloaded));
            }
            else
            {
                Assert.That(placeholders, Is.Not.Null);
                Assert.That(placeholders!.Requests.Select(request => request.RelativePath), Does.Contain(relativePath));
                Assert.That(File.Exists(fullPath), Is.False);
            }
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_RemoteFileReplacesTrackedLocalDirectoryAndClearsDirectoryState(
            SyncPairMaterializationMode materializationMode)
        {
            const string relativePath = "Shared/item";
            string directoryPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directoryPath);
            File.WriteAllText(Path.Combine(directoryPath, "local.txt"), "local");
            RemoteDirectorySnapshot baselineDirectory = RemoteDirectory(relativePath);
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror => null,
                SyncPairMaterializationMode.WindowsVirtualFiles => new FakeRemoteFilePlaceholderWriter(),
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(relativePath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: placeholders);
            await InsertDirectoryBaselineAsync(stateStore, relativePath, baselineDirectory.Node);

            SyncRunResult result = await engine.RunOnceAsync(Pair(materializationMode));

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories), Has.Length.EqualTo(1));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Conflict));
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.File));
            });
            string fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (materializationMode == SyncPairMaterializationMode.FullMirror)
            {
                Assert.That(File.ReadAllText(fullPath), Is.EqualTo("remote"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Downloaded));
            }
            else
            {
                Assert.That(placeholders, Is.Not.Null);
                Assert.That(placeholders!.Requests.Select(request => request.RelativePath), Does.Contain(relativePath));
                Assert.That(File.Exists(fullPath), Is.False);
            }
        }

        [Test]
        public async Task RunOnceAsync_RemoteDirectoryPreservesLocalFileAsConflict()
        {
            const string relativePath = "Shared/item";
            WriteFile(relativePath, "local");
            LocalFileSnapshot local = LocalFile(relativePath, "local");
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory(relativePath);
            RemoteTreeSnapshot remoteTree = EmptyRemoteTree();
            remoteTree.Directories.Add(remoteDirectory);
            FakeLocalFileScanner scanner = new(local);
            SyncEngine engine = CreateEngine(
                scanner,
                remoteTree,
                new FakeRemoteFileSynchronizer(),
                out SqliteSyncStateStore stateStore,
                new FakeRemoteDirectorySynchronizer());

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories), Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories)[0]), Is.EqualTo("local"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[]
                {
                    SyncActivityKind.Conflict,
                    SyncActivityKind.Downloaded,
                }));
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.Directory));
            });
        }

        [Test]
        public async Task RunOnceAsync_RemoteDirectoryWithChildPreservesLocalFileAsConflict()
        {
            const string relativePath = "Shared/item";
            const string childPath = relativePath + "/remote.txt";
            WriteFile(relativePath, "local");
            LocalFileSnapshot local = LocalFile(relativePath, "local");
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory(relativePath);
            NodeFileManifestDto remoteFile = RemoteFile(childPath, HashText("remote"), sizeBytes: 6);
            remoteFile.NodeId = remoteDirectory.Node.Id;
            RemoteTreeSnapshot remoteTree = EmptyRemoteTree();
            remoteTree.Directories.Add(remoteDirectory);
            remoteTree.Files.Add(new RemoteFileSnapshot
            {
                RelativePath = childPath,
                File = remoteFile,
            });
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remoteFile.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                remoteTree,
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                new FakeRemoteDirectorySynchronizer());

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string childFullPath = Path.Combine(_root, childPath.Replace('/', Path.DirectorySeparatorChar));
            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(childFullPath), Is.EqualTo("remote"));
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories), Has.Length.EqualTo(1));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Conflict));
                Assert.That(result.Activities.Count(activity => activity.Kind == SyncActivityKind.Downloaded), Is.EqualTo(2));
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.Directory));
            });
        }

        [Test]
        public async Task RunOnceAsync_RemoteTrackedDirectoryPreservesLocalFileAsConflict()
        {
            const string relativePath = "Shared/item";
            const string childPath = relativePath + "/remote.txt";
            WriteFile(relativePath, "local");
            LocalFileSnapshot local = LocalFile(relativePath, "local");
            RemoteDirectorySnapshot remoteDirectory = RemoteDirectory(relativePath);
            NodeFileManifestDto remoteFile = RemoteFile(childPath, HashText("remote"), sizeBytes: 6);
            remoteFile.NodeId = remoteDirectory.Node.Id;
            RemoteTreeSnapshot remoteTree = EmptyRemoteTree();
            remoteTree.Directories.Add(remoteDirectory);
            remoteTree.Files.Add(new RemoteFileSnapshot
            {
                RelativePath = childPath,
                File = remoteFile,
            });
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remoteFile.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                remoteTree,
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                new FakeRemoteDirectorySynchronizer());
            await InsertDirectoryBaselineAsync(stateStore, relativePath, remoteDirectory.Node);
            await InsertBaselineAsync(stateStore, childPath, remoteFile.ContentHash, remoteFile, remoteFile.SizeBytes);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string childFullPath = Path.Combine(_root, childPath.Replace('/', Path.DirectorySeparatorChar));
            string[] conflictFiles = Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            SyncStateEntry? directoryEntry = await stateStore.GetAsync("pair-a", relativePath);
            SyncStateEntry? childEntry = await stateStore.GetAsync("pair-a", childPath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(childFullPath), Is.EqualTo("remote"));
                Assert.That(conflictFiles, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(conflictFiles.Single()), Is.EqualTo("local"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Does.Contain(SyncActivityKind.Conflict));
                Assert.That(directoryEntry?.Kind, Is.EqualTo(SyncEntryKind.Directory));
                Assert.That(childEntry?.Kind, Is.EqualTo(SyncEntryKind.File));
                Assert.That(childEntry?.RemoteContentHash, Is.EqualTo(remoteFile.ContentHash));
            });
        }

        [Test]
        public async Task RunOnceAsync_RemoteFileTypeChangePreservesLocalMovedChild()
        {
            const string directoryPath = "Shared/item";
            const string sourceChildPath = directoryPath + "/old.txt";
            const string movedChildPath = "Shared/old.txt";
            WriteFile(movedChildPath, "child");
            LocalFileSnapshot movedChild = LocalFile(movedChildPath, "child");
            RemoteDirectorySnapshot baselineDirectory = RemoteDirectory(directoryPath);
            NodeFileManifestDto baselineChild = RemoteFile(sourceChildPath, HashText("child"), sizeBytes: 5);
            baselineChild.NodeId = baselineDirectory.Node.Id;
            NodeFileManifestDto remoteFile = RemoteFile(directoryPath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remoteFile.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeLocalFileScanner scanner = new(movedChild);
            scanner.Directories.Add(LocalDirectory(directoryPath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remoteFile),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertDirectoryBaselineAsync(stateStore, directoryPath, baselineDirectory.Node);
            await InsertBaselineAsync(stateStore, sourceChildPath, baselineChild.ContentHash, baselineChild, baselineChild.SizeBytes);
            SyncRunOptions options = new()
            {
                Scope = SyncRunScope.ForFull([new LocalPathRename(sourceChildPath, movedChildPath)]),
            };

            SyncRunResult result = await engine.RunOnceAsync(Pair(), options);

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(_root, movedChildPath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
                Assert.That(File.ReadAllText(Path.Combine(_root, movedChildPath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("child"));
                Assert.That(File.ReadAllText(Path.Combine(_root, directoryPath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("remote"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[]
                {
                    SyncActivityKind.Downloaded,
                    SyncActivityKind.Uploaded,
                }));
            });
        }

        [Test]
        public async Task RunOnceAsync_RemoteFileTypeChangeWithMovedAndNewChildrenPreservesConflict()
        {
            const string directoryPath = "Shared/item";
            const string sourceChildPath = directoryPath + "/old.txt";
            const string movedChildPath = "Shared/old.txt";
            const string newChildPath = directoryPath + "/new.txt";
            WriteFile(movedChildPath, "child");
            WriteFile(newChildPath, "new");
            LocalFileSnapshot movedChild = LocalFile(movedChildPath, "child");
            LocalFileSnapshot newChild = LocalFile(newChildPath, "new");
            RemoteDirectorySnapshot baselineDirectory = RemoteDirectory(directoryPath);
            NodeFileManifestDto baselineChild = RemoteFile(sourceChildPath, HashText("child"), sizeBytes: 5);
            baselineChild.NodeId = baselineDirectory.Node.Id;
            NodeFileManifestDto remoteFile = RemoteFile(directoryPath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remoteFile.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeLocalFileScanner scanner = new(movedChild, newChild);
            scanner.Directories.Add(LocalDirectory(directoryPath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remoteFile),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertDirectoryBaselineAsync(stateStore, directoryPath, baselineDirectory.Node);
            await InsertBaselineAsync(stateStore, sourceChildPath, baselineChild.ContentHash, baselineChild, baselineChild.SizeBytes);
            SyncRunOptions options = new()
            {
                Scope = SyncRunScope.ForFull([new LocalPathRename(sourceChildPath, movedChildPath)]),
            };

            SyncRunResult result = await engine.RunOnceAsync(Pair(), options);

            string[] conflictDirectories = Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, directoryPath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("remote"));
                Assert.That(conflictDirectories, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(conflictDirectories[0], "new.txt")), Is.EqualTo("new"));
                Assert.That(File.ReadAllText(Path.Combine(_root, movedChildPath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("child"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[]
                {
                    SyncActivityKind.Conflict,
                    SyncActivityKind.Downloaded,
                    SyncActivityKind.Uploaded,
                }));
            });
        }
    }
}
