using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(false, false, false)]
        [TestCase(false, false, false, true)]
        [TestCase(true, false, false, true)]
        [TestCase(true, false, true, false, true)]
        [TestCase(false, true, false)]
        [TestCase(true, false, false)]
        [TestCase(true, true, false)]
        [TestCase(true, false, true)]
        [TestCase(true, true, true)]
        public async Task NestedMovesBeforeSync_PreserveOriginalTree(
            bool online, bool full, bool missedEvents, bool childFirst = false, bool onlyParent = false)
        {
            const string from = "Collection";
            const string to = "Updated";
            const string childFrom = from + "/Shelf";
            const string childTo = to + "/Sorted/Shelf";
            const string name = "/item.txt";
            const string body = "content";
            RemoteDirectorySnapshot root = RemoteDirectory(from);
            RemoteDirectorySnapshot group = RemoteDirectory(from + "/Sorted", root.Node.Id);
            RemoteDirectorySnapshot child = RemoteDirectory(childFrom, root.Node.Id);
            NodeFileManifestDto file = RemoteFile(childFrom + name, HashText(body), sizeBytes: body.Length);
            file.NodeId = child.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(file);
            tree.Directories.AddRange([root, group, child]);
            FakeRemoteDirectorySynchronizer folders = new();
            folders.ExistingDirectories.AddRange([root.Node, group.Node, child.Node]);
            FakeRemoteFileSynchronizer files = new();
            SqliteSyncStateStore store = new(_databasePath);
            foreach (RemoteDirectorySnapshot dir in tree.Directories)
            {
                await InsertDirectoryBaselineAsync(store, dir.RelativePath, dir.Node);
            }
            ILocalFileScanner scanner;
            DirectoryIdentityPlaceholderWriter? writer = null;
            SyncPair pair;
            if (online)
            {
                pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
                LocalFileSnapshot placeholder = CloudFilesPlaceholderLocal(childTo + name, file.SizeBytes);
                placeholder.LastWriteUtc = file.UpdatedAt;
                scanner = new FakeLocalFileScanner(placeholder)
                {
                    Directories = { LocalDirectory(to), LocalDirectory(to + "/Sorted"), LocalDirectory(childTo) },
                };
                writer = new(new Dictionary<string, Guid>
                {
                    [to] = root.Node.Id, [to + "/Sorted"] = group.Node.Id, [childTo] = child.Node.Id,
                });
                await InsertPlaceholderBaselineAsync(store, childFrom + name, file);
            }
            else
            {
                pair = Pair();
                scanner = new LocalFileScanner();
                WriteFile(childFrom + name, body);
                Directory.CreateDirectory(Path.Combine(_root, from, "Sorted"));
                Directory.Move(Path.Combine(_root, from), Path.Combine(_root, to));
                Directory.Move(Path.Combine(_root, to, "Shelf"), Path.Combine(_root, childTo));
                await InsertBaselineAsync(store, childFrom + name, file.ContentHash, file, body.Length);
            }
            LocalPathRename[] events = childFirst
                ? [new(childFrom, from + "/Sorted/Shelf"), new(from, to)]
                : [new(from, to), new(to + "/Shelf", childTo)];
            string[] changes = [.. events.SelectMany(rename => new[] { rename.SourcePath, rename.TargetPath })];
            if (missedEvents)
            {
                events = [];
                changes = onlyParent ? [to] : [to, childTo];
            }
            SyncRunOptions options = new()
            {
                Scope = full ? SyncRunScope.ForFull(changes, [], events)
                    : SyncRunScope.ForLocalChangedPaths(changes, [], events),
            };
            SyncEngine engine = new(scanner, new DescendantPathRemoteTreeCrawler(tree), files,
                store, remoteDirectories: folders, remoteFilePlaceholderWriter: writer);
            SyncRunResult result = await engine.RunOnceAsync(pair, options);
            Assert.Multiple(() =>
            {
                Assert.That(folders.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(folders.Creates, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(files.Moves, Is.Empty);
                Assert.That(folders.Renames, Is.EqualTo(new[] { (root.Node.Id, to) }));
                Assert.That(folders.DirectoryMoves, Is.EqualTo(new[] { (child.Node.Id, group.Node.Id) }));
                Assert.That(result.RequiresUserAction, Is.False);
            });
            Assert.That((await store.GetAsync("pair-a", childTo))?.RemoteNodeId, Is.EqualTo(child.Node.Id));
            Assert.That((await store.GetAsync("pair-a", childTo + name))?.RemoteFileId, Is.EqualTo(file.Id));
            Assert.That(await store.GetAsync("pair-a", childFrom), Is.Null);
            Assert.That(await store.GetAsync("pair-a", to + "/Shelf"), Is.Null);
            RemoteTreeSnapshot updated = RemoteTree();
            updated.Directories.AddRange([
                new RemoteDirectorySnapshot { RelativePath = to, Node = root.Node },
                new RemoteDirectorySnapshot { RelativePath = to + "/Sorted", Node = group.Node },
                new RemoteDirectorySnapshot { RelativePath = childTo, Node = child.Node },
            ]);
            root.Node.Name = to;
            child.Node.ParentId = group.Node.Id;
            updated.Files.Add(new RemoteFileSnapshot { RelativePath = childTo + name, File = file });
            SqliteSyncStateStore restartedStore = new(_databasePath);
            SyncEngine restarted = new(scanner, new DescendantPathRemoteTreeCrawler(updated), files,
                restartedStore, remoteDirectories: folders, remoteFilePlaceholderWriter: writer);
            SyncRunResult second = await restarted.RunOnceAsync(pair);
            Assert.Multiple(() =>
            {
                Assert.That(second.RequiresUserAction, Is.False);
                Assert.That(folders.Renames, Has.Count.EqualTo(1));
                Assert.That(folders.DirectoryMoves, Has.Count.EqualTo(1));
                Assert.That(folders.Creates, Is.Empty);
                Assert.That(folders.Deletes, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(files.Moves, Is.Empty);
            });
            IReadOnlyList<SyncStateEntry> finalState = await restartedStore.LoadPairAsync("pair-a");
            Assert.That(finalState.Select(entry => entry.RelativePath), Is.EquivalentTo(
                new[] { to, to + "/Sorted", childTo, childTo + name }));
            if (!online)
            {
                Assert.That(await File.ReadAllTextAsync(Path.Combine(_root, childTo + name)), Is.EqualTo(body));
            }
        }
    }
}
