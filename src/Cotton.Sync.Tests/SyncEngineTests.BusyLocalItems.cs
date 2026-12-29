// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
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
        public async Task RunOnceAsync_FollowsRemoteFileMoveAfterBusyFileIsReleased()
        {
            const string sourcePath = "Docs/report.txt";
            const string targetPath = "Archive/report.txt";
            RemoteDirectorySnapshot docs = RemoteDirectory("Docs");
            RemoteDirectorySnapshot archive = RemoteDirectory("Archive");
            BusyLocalWriter writer = new(sourcePath);
            BusyItemSetup setup = await CreateBusyItemSetupAsync(writer, [docs], [sourcePath]);
            NodeFileManifestDto notes = setup.AddRemoteFile("notes.txt", "notes");
            setup.Tree.Directories.Add(archive);
            setup.MoveRemoteFile(sourcePath, targetPath, archive.Node.Id);

            SyncRunResult blocked = await setup.RunAsync();
            IReadOnlyList<SyncStateEntry> blockedState = await setup.StateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(blocked.RequiresUserAction, Is.False);
                Assert.That(blocked.DeferredLocalPaths, Does.Contain(sourcePath).And.Contain(targetPath));
                Assert.That(File.ReadAllText(LocalPath(sourcePath)), Is.EqualTo(sourcePath));
                Assert.That(File.Exists(LocalPath(targetPath)), Is.False);
                Assert.That(File.ReadAllText(LocalPath("notes.txt")), Is.EqualTo("notes"));
                Assert.That(blockedState.Select(entry => entry.RelativePath), Does.Contain(sourcePath));
            });

            writer.Release();
            SyncRunResult released = await setup.RunAsync(blocked.DeferredLocalPaths);
            IReadOnlyList<SyncStateEntry> state = await setup.StateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(released.HasDeferredLocalPaths, Is.False);
                Assert.That(Directory.Exists(LocalPath("Docs")), Is.False);
                Assert.That(File.ReadAllText(LocalPath(targetPath)), Is.EqualTo(sourcePath));
                Assert.That(state.Select(entry => entry.RelativePath),
                    Is.EquivalentTo(new[] { "Archive", targetPath, "notes.txt" }));
                Assert.That(setup.RemoteFiles.DownloadCalls, Is.EqualTo(new[] { notes.Id }));
                Assert.That(setup.RemoteFiles.Uploads, Is.Empty);
                Assert.That(setup.RemoteFiles.Deletes, Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_FollowsRemoteDirectoryMoveAfterBusyFileIsReleased()
        {
            RemoteDirectorySnapshot projects = RemoteDirectory("Projects");
            RemoteDirectorySnapshot source = RemoteDirectory("Projects/Source", projects.Node.Id);
            RemoteDirectorySnapshot empty = RemoteDirectory("Projects/Empty", projects.Node.Id);
            RemoteDirectorySnapshot archive = RemoteDirectory("Archive");
            BusyLocalWriter writer = new("Projects/Source/open.txt");
            BusyItemSetup setup = await CreateBusyItemSetupAsync(
                writer, [projects, source, empty], ["Projects/Source/open.txt", "Projects/plan.txt", "stale.txt"]);
            NodeFileManifestDto notes = setup.AddRemoteFile("Archive/notes.txt", "notes");
            setup.Tree.Directories.Add(archive);
            setup.MoveRemoteDirectory("Projects", "Archive/Projects", archive.Node.Id);
            setup.Tree.Files.RemoveAll(file => file.RelativePath == "stale.txt");
            string[] localEntries = [.. ListLocalEntries("Projects")];

            SyncRunResult blocked = await setup.RunAsync(maximumLocalDeletes: 1);
            IReadOnlyList<SyncStateEntry> blockedState = await setup.StateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(blocked.RequiresUserAction, Is.False);
                Assert.That(ListLocalEntries("Projects"), Is.EquivalentTo(localEntries));
                Assert.That(Directory.Exists(LocalPath("Archive/Projects")), Is.False);
                Assert.That(File.ReadAllText(LocalPath("Archive/notes.txt")), Is.EqualTo("notes"));
                Assert.That(File.Exists(LocalPath("stale.txt")), Is.False);
                Assert.That(blockedState.Select(entry => entry.RelativePath), Is.EquivalentTo(new[]
                {
                    "Archive", "Archive/notes.txt", "Projects", "Projects/Empty", "Projects/plan.txt",
                    "Projects/Source", "Projects/Source/open.txt",
                }));
            });

            writer.Release();
            SyncRunResult released = await setup.RunAsync(blocked.DeferredLocalPaths);
            IReadOnlyList<SyncStateEntry> state = await setup.StateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(released.HasDeferredLocalPaths, Is.False);
                Assert.That(Directory.Exists(LocalPath("Projects")), Is.False);
                Assert.That(ListLocalEntries("Archive/Projects"), Is.EquivalentTo(localEntries));
                Assert.That(state.Select(entry => entry.RelativePath), Is.EquivalentTo(new[]
                {
                    "Archive", "Archive/notes.txt", "Archive/Projects", "Archive/Projects/Empty",
                    "Archive/Projects/plan.txt", "Archive/Projects/Source", "Archive/Projects/Source/open.txt",
                }));
                Assert.That(setup.RemoteFiles.DownloadCalls, Is.EqualTo(new[] { notes.Id }));
                Assert.That(setup.RemoteFiles.Uploads, Is.Empty);
                Assert.That(setup.RemoteFiles.Deletes, Is.Empty);
            });
        }

        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_KeepsItemsMovedIntoBusyDirectoryUntilItIsReleased(SyncPairMaterializationMode mode)
        {
            RemoteDirectorySnapshot docs = RemoteDirectory("Docs");
            RemoteDirectorySnapshot photos = RemoteDirectory("Photos");
            BusyLocalWriter writer = new("Docs/open.txt");
            BusyItemSetup setup = await CreateBusyItemSetupAsync(
                writer, [docs, photos], ["Docs/open.txt", "Photos/cat.txt", "loose.txt"], mode);
            setup.MoveRemoteDirectory("Docs", "Papers", _remoteRootNodeId);
            setup.MoveRemoteDirectory("Photos", "Papers/Photos", docs.Node.Id);
            setup.MoveRemoteFile("loose.txt", "Papers/loose.txt", docs.Node.Id);

            SyncRunResult blocked = await setup.RunAsync();
            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(LocalPath("Papers")), Is.False);
                Assert.That(File.Exists(LocalPath("Docs/open.txt")), Is.True);
                Assert.That(File.Exists(LocalPath("Photos/cat.txt")), Is.True);
                Assert.That(File.Exists(LocalPath("loose.txt")), Is.True);
            });

            writer.Release();
            SyncRunResult released = await setup.RunAsync(blocked.DeferredLocalPaths);
            IReadOnlyList<SyncStateEntry> state = await setup.StateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(released.HasDeferredLocalPaths, Is.False);
                Assert.That(Directory.GetFiles(_root, "*.txt", SearchOption.AllDirectories)
                    .Select(path => Path.GetRelativePath(_root, path).Replace('\\', '/')),
                    Is.EquivalentTo(new[] { "Papers/open.txt", "Papers/Photos/cat.txt", "Papers/loose.txt" }));
                Assert.That(state.Select(entry => entry.RelativePath), Is.EquivalentTo(new[]
                {
                    "Papers", "Papers/loose.txt", "Papers/open.txt", "Papers/Photos", "Papers/Photos/cat.txt",
                }));
                Assert.That(setup.RemoteFiles.DownloadCalls, Is.Empty);
                Assert.That(setup.RemoteFiles.Uploads, Is.Empty);
                Assert.That(setup.RemoteFiles.Deletes, Is.Empty);
            });
        }

        [TestCase("Docs/open.txt")]
        [TestCase("Docs")]
        public async Task RunOnceAsync_DeletesRemotelyRemovedDirectoryAfterBusyItemIsReleased(string busyPath)
        {
            RemoteDirectorySnapshot docs = RemoteDirectory("Docs");
            BusyLocalWriter writer = new(busyPath);
            BusyItemSetup setup = await CreateBusyItemSetupAsync(
                writer, [docs], ["Docs/open.txt", "Docs/closed.txt", "stale.txt"]);
            setup.Tree.Directories.Clear();
            setup.Tree.Files.Clear();
            setup.AddRemoteFile("notes.txt", "notes");

            SyncRunResult blocked = await setup.RunAsync();
            Assert.Multiple(() =>
            {
                Assert.That(blocked.RequiresUserAction, Is.False);
                Assert.That(blocked.HasDeferredLocalPaths, Is.True);
                Assert.That(Directory.Exists(LocalPath("Docs")), Is.True);
                Assert.That(File.Exists(LocalPath("Docs/open.txt")), Is.EqualTo(busyPath == "Docs/open.txt"));
                Assert.That(File.Exists(LocalPath("Docs/closed.txt")), Is.False);
                Assert.That(File.Exists(LocalPath("stale.txt")), Is.False);
                Assert.That(File.ReadAllText(LocalPath("notes.txt")), Is.EqualTo("notes"));
            });

            writer.Release();
            SyncRunResult released = await setup.RunAsync(blocked.DeferredLocalPaths);
            IReadOnlyList<SyncStateEntry> state = await setup.StateStore.LoadPairAsync("pair-a");
            Assert.Multiple(() =>
            {
                Assert.That(released.HasDeferredLocalPaths, Is.False);
                Assert.That(Directory.Exists(LocalPath("Docs")), Is.False);
                Assert.That(state.Select(entry => entry.RelativePath), Is.EqualTo(new[] { "notes.txt" }));
                Assert.That(setup.RemoteFiles.Uploads, Is.Empty);
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task RunOnceAsync_ResolvesTypeConflictAfterBusyItemIsReleased(bool localIsDirectory)
        {
            string localFilePath = localIsDirectory ? "item/open.txt" : "item";
            string remoteFilePath = localIsDirectory ? "item" : "item/remote.txt";
            BusyLocalWriter writer = new(localFilePath);
            BusyItemSetup setup = await CreateBusyItemSetupAsync(writer, [], []);
            WriteFile(localFilePath, "local");
            setup.AddRemoteFile(remoteFilePath, "remote");
            setup.AddRemoteFile("notes.txt", "notes");
            if (!localIsDirectory)
            {
                setup.Tree.Directories.Add(RemoteDirectory("item"));
            }

            SyncRunResult blocked = await setup.RunAsync();
            Assert.Multiple(() =>
            {
                Assert.That(blocked.RequiresUserAction, Is.False);
                Assert.That(blocked.HasDeferredLocalPaths, Is.True);
                Assert.That(File.ReadAllText(LocalPath(localFilePath)), Is.EqualTo("local"));
                Assert.That(File.ReadAllText(LocalPath("notes.txt")), Is.EqualTo("notes"));
                Assert.That(setup.RemoteFiles.Uploads, Is.Empty);
            });

            writer.Release();
            await setup.RunAsync(blocked.DeferredLocalPaths);
            string[] preserved = Directory.GetFileSystemEntries(_root, "item (Cotton conflict *");
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(LocalPath(remoteFilePath)), Is.EqualTo("remote"));
                Assert.That(preserved, Has.Length.EqualTo(1));
            });
        }

        private async Task<BusyItemSetup> CreateBusyItemSetupAsync(
            BusyLocalWriter writer,
            IReadOnlyList<RemoteDirectorySnapshot> directories,
            IReadOnlyList<string> filePaths,
            SyncPairMaterializationMode mode = SyncPairMaterializationMode.FullMirror)
        {
            BusyItemSetup setup = new(this, writer, new SqliteSyncStateStore(_databasePath), EmptyRemoteTree(), mode);
            await setup.StateStore.InitializeAsync();
            foreach (RemoteDirectorySnapshot directory in directories)
            {
                Directory.CreateDirectory(LocalPath(directory.RelativePath));
                setup.Tree.Directories.Add(directory);
                await InsertDirectoryBaselineAsync(setup.StateStore, directory.RelativePath, directory.Node);
            }

            foreach (string path in filePaths)
            {
                WriteFile(path, path);
                NodeFileManifestDto file = setup.AddRemoteFile(path, path);
                await InsertBaselineAsync(setup.StateStore, path, HashText(path), file, path.Length);
            }

            return setup;
        }

        private string LocalPath(string relativePath)
        {
            return Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        private IEnumerable<string> ListLocalEntries(string relativePath)
        {
            string path = LocalPath(relativePath);
            return Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)
                .Select(entry => Path.GetRelativePath(path, entry));
        }

        private class BusyItemSetup(
            SyncEngineTests owner,
            BusyLocalWriter writer,
            SqliteSyncStateStore stateStore,
            RemoteTreeSnapshot tree,
            SyncPairMaterializationMode mode)
        {
            public FakeRemoteFileSynchronizer RemoteFiles { get; } = new();

            public SqliteSyncStateStore StateStore { get; } = stateStore;

            public RemoteTreeSnapshot Tree { get; } = tree;

            public NodeFileManifestDto AddRemoteFile(string relativePath, string content)
            {
                NodeFileManifestDto file = owner.RemoteFile(relativePath, HashText(content), sizeBytes: content.Length);
                RemoteFiles.Downloads[file.Id] = Encoding.UTF8.GetBytes(content);
                Tree.Files.Add(new RemoteFileSnapshot { RelativePath = relativePath, File = file });
                return file;
            }

            public void MoveRemoteFile(string sourcePath, string targetPath, Guid targetNodeId)
            {
                RemoteFileSnapshot source = Tree.Files.Single(file => file.RelativePath == sourcePath);
                NodeFileManifestDto moved = owner.RemoteFile(
                    targetPath, source.File.ContentHash!, source.File.Id, source.File.SizeBytes);
                moved.NodeId = targetNodeId;
                Tree.Files.Remove(source);
                Tree.Files.Add(new RemoteFileSnapshot { RelativePath = targetPath, File = moved });
                Tree.Directories.RemoveAll(directory => directory.RelativePath == Path.GetDirectoryName(sourcePath));
            }

            public void MoveRemoteDirectory(string sourcePath, string targetPath, Guid targetParentId)
            {
                foreach (RemoteDirectorySnapshot source in Tree.Directories
                             .Where(directory => IsWithin(directory.RelativePath, sourcePath)).ToArray())
                {
                    string path = targetPath + source.RelativePath[sourcePath.Length..];
                    Tree.Directories.Remove(source);
                    Tree.Directories.Add(new RemoteDirectorySnapshot
                    {
                        RelativePath = path,
                        Node = new NodeDto
                        {
                            Id = source.Node.Id,
                            ParentId = source.RelativePath == sourcePath ? targetParentId : source.Node.ParentId,
                            Name = path.Split('/')[^1],
                        },
                    });
                }

                foreach (RemoteFileSnapshot source in Tree.Files
                             .Where(file => IsWithin(file.RelativePath, sourcePath)).ToArray())
                {
                    Tree.Files.Remove(source);
                    Tree.Files.Add(new RemoteFileSnapshot
                    {
                        RelativePath = targetPath + source.RelativePath[sourcePath.Length..],
                        File = source.File,
                    });
                }
            }

            public Task<SyncRunResult> RunAsync(
                IReadOnlyList<string>? scope = null,
                int maximumLocalDeletes = 100)
            {
                SyncEngine engine = new(
                    new LocalFileScanner(),
                    new FakeRemoteTreeCrawler(Tree),
                    RemoteFiles,
                    StateStore,
                    writer);
                return engine.RunOnceAsync(owner.Pair(mode), new SyncRunOptions
                {
                    MaximumLocalDeletesPerRun = maximumLocalDeletes,
                    Scope = scope is null ? SyncRunScope.Full : SyncRunScope.ForLocalChangedPaths(scope),
                });
            }

            private static bool IsWithin(string path, string directoryPath)
            {
                return path == directoryPath || path.StartsWith(directoryPath + "/", StringComparison.Ordinal);
            }
        }
    }
}
