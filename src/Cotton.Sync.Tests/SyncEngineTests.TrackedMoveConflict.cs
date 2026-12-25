using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public async Task TrackedMoveConflict_VerifiesCloudMergeAfterOldParentWasRemoved(bool full, bool sameFileId)
        {
            await CheckCloudMergeAsync(full, sameFileId);
        }

        [TestCase("changed")]
        [TestCase("size")]
        [TestCase("missing")]
        [TestCase("missing-root-file")]
        [TestCase("parent-only")]
        [TestCase("incomplete-root")]
        [TestCase("incomplete")]
        [TestCase("identity")]
        [TestCase("delete")]
        [TestCase("sibling")]
        [TestCase("alias")]
        [TestCase("third-location")]
        public async Task TrackedMoveConflict_RejectsUnverifiedCloudMerge(string issue)
        {
            await CheckCloudMergeAsync(full: false, sameFileId: false, issue);
        }

        private async Task CheckCloudMergeAsync(bool full, bool sameFileId, string? issue = null)
        {
            const string source = "Library/Books/Reference";
            const string target = "Books/Reference";
            const string oldFile = source + "/manual.pdf";
            const string newFile = target + "/manual.pdf";
            RemoteDirectorySnapshot library = RemoteDirectory("Library");
            RemoteDirectorySnapshot previous = RemoteDirectory("Library/Books", library.Node.Id);
            RemoteDirectorySnapshot original = RemoteDirectory(source, previous.Node.Id);
            RemoteDirectorySnapshot current = RemoteDirectory("Books");
            current.HasCompleteChildListing = issue != "incomplete-root";
            RemoteDirectorySnapshot destination = RemoteDirectory(target, current.Node.Id);
            destination.HasCompleteChildListing = issue != "incomplete";
            SqliteSyncStateStore store = new(_databasePath);
            foreach (RemoteDirectorySnapshot directory in new[] { library, previous, original, current, destination })
            {
                await InsertDirectoryBaselineAsync(store, directory.RelativePath, directory.Node);
            }
            NodeFileManifestDto old = RemoteFile(oldFile, HashText("old"), sizeBytes: 3);
            old.NodeId = original.Node.Id;
            await InsertPlaceholderBaselineAsync(store, oldFile, old);
            if (issue == "missing")
            {
                await InsertPlaceholderBaselineAsync(store, source + "/second.pdf", RemoteFile(source + "/second.pdf", HashText("two")));
            }
            const string rootFile = "Library/Books/index.txt";
            NodeFileManifestDto index = RemoteFile(rootFile, HashText("index"), sizeBytes: 5);
            index.NodeId = previous.Node.Id;
            await InsertPlaceholderBaselineAsync(store, rootFile, index);
            NodeFileManifestDto merged = RemoteFile(newFile, issue == "changed" ? HashText("new") : old.ContentHash,
                sameFileId ? old.Id : null, issue == "size" ? 4 : 3);
            merged.NodeId = destination.Node.Id;
            RemoteTreeSnapshot tree = RemoteTree(merged);
            if (issue is not ("missing-root-file" or "parent-only"))
            {
                NodeFileManifestDto rootCopy = RemoteFile("Books/index.txt", index.ContentHash, index.Id, index.SizeBytes);
                rootCopy.NodeId = current.Node.Id;
                tree.Files.Add(new RemoteFileSnapshot { RelativePath = "Books/index.txt", File = rootCopy });
            }
            tree.Directories.AddRange([current, destination]);
            FakeLocalFileScanner scanner = new();
            scanner.Directories.AddRange([LocalDirectory("Books"), LocalDirectory(target)]);
            Dictionary<string, Guid> ids = new() { [target] = original.Node.Id };
            if (issue == "sibling")
            {
                RemoteDirectorySnapshot sibling = RemoteDirectory("Library/Books/Other", previous.Node.Id);
                RemoteDirectorySnapshot second = RemoteDirectory("Books/Other", current.Node.Id);
                await InsertDirectoryBaselineAsync(store, sibling.RelativePath, sibling.Node);
                await InsertDirectoryBaselineAsync(store, second.RelativePath, second.Node);
                tree.Directories.Add(second);
                scanner.Directories.Add(LocalDirectory(second.RelativePath));
                ids.Add(second.RelativePath, sibling.Node.Id);
            }
            if (issue == "alias")
            {
                await InsertDirectoryBaselineAsync(store, "Archive/Reference", original.Node);
            }
            if (issue == "third-location")
            {
                tree.Directories.Add(new RemoteDirectorySnapshot { RelativePath = "Archive", Node = original.Node });
            }
            DirectoryIdentityPlaceholderWriter writer = new(ids)
            {
                ChangeAfterRead = issue == "identity",
            };
            FakeRemoteFileSynchronizer files = new();
            FakeRemoteDirectorySynchronizer folders = new();
            DescendantPathRemoteTreeCrawler crawler = new(tree);
            RecordingLogger<SyncEngine> logger = new();
            SyncEngine engine = new(scanner, crawler, files, store,
                remoteDirectories: folders, remoteFilePlaceholderWriter: writer, logger: logger);
            string[] changed = issue == "parent-only" ? ["Books"] : [target, "Books/Other", "Archive"];
            SyncRunOptions options = new()
            {
                Scope = full ? SyncRunScope.Full
                    : SyncRunScope.ForLocalChangedPaths(changed, issue == "delete" ? [target] : []),
            };
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);
            SyncRunResult result = await engine.RunOnceAsync(pair, options);
            SqliteSyncStateStore reopened = new(_databasePath);
            Assert.That(result.RequiresUserAction, Is.EqualTo(issue is not null), result.ActionRequiredMessage);
            Assert.That((await reopened.GetAsync("pair-a", target))?.RemoteNodeId, Is.EqualTo(destination.Node.Id));
            if (issue is "missing" or "changed" or "size" or "missing-root-file")
            {
                string path = issue switch
                {
                    "missing" => "Books/Reference/second.pdf",
                    "missing-root-file" => "Books/index.txt",
                    _ => newFile,
                };
                Assert.That(logger.Entries.Any(entry => entry.Message.Contains("Folder merge", StringComparison.Ordinal)
                    && entry.Message.Contains(path, StringComparison.OrdinalIgnoreCase)), Is.True);
            }
            if (issue is null)
            {
                Assert.That(await reopened.GetAsync("pair-a", source), Is.Null);
                Assert.That((await reopened.GetAsync("pair-a", newFile))?.RemoteFileId, Is.EqualTo(merged.Id));
                string[] expected = full ? [newFile, "Books/index.txt"] : [newFile];
                Assert.That(writer.Requests.Select(item => item.RelativePath), Is.EquivalentTo(expected));
                scanner.Files.Add(CloudFilesPlaceholderLocal(newFile, merged.SizeBytes));
                if (full)
                {
                    scanner.Files.Add(CloudFilesPlaceholderLocal("Books/index.txt", index.SizeBytes));
                }
                SyncEngine restarted = new(scanner, new DescendantPathRemoteTreeCrawler(tree), files, reopened,
                    remoteDirectories: folders, remoteFilePlaceholderWriter: writer);
                SyncRunResult repeat = await restarted.RunOnceAsync(pair, options);
                Assert.That(repeat.RequiresUserAction, Is.False, repeat.ActionRequiredMessage);
                Assert.That(writer.Requests, Has.Count.EqualTo(expected.Length));
            }
            else
            {
                Assert.That((await reopened.GetAsync("pair-a", source))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
                Assert.That((await reopened.GetAsync("pair-a", oldFile))?.RemoteFileId, Is.EqualTo(old.Id));
                Assert.That((await reopened.GetAsync("pair-a", rootFile))?.RemoteFileId, Is.EqualTo(index.Id));
                if (issue == "alias")
                {
                    Assert.That((await reopened.GetAsync("pair-a", "Archive/Reference"))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
                }
                Assert.That(await reopened.GetAsync("pair-a", "Archive"), Is.Null);
                Assert.That(writer.Requests, Is.Empty);
            }
            Assert.Multiple(() =>
            {
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Moves, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(folders.Creates, Is.Empty);
                Assert.That(folders.DirectoryMoves, Is.Empty);
                Assert.That(folders.Renames, Is.Empty);
                Assert.That(folders.Deletes, Is.Empty);
                Assert.That(crawler.FullCrawlCalls, Is.EqualTo(full ? 1 : 0));
            });
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public async Task TrackedMoveConflict_PreservesBothTreesAndTransfersIndependentFiles(bool full, bool originalInCloud)
        {
            const string oldRoot = "Library/Books";
            const string newRoot = "Books";
            const string source = oldRoot + "/Section/Reference";
            const string target = newRoot + "/Section/Reference";
            const string upload = "Bookshelf/new.txt";
            const string download = "incoming.txt";
            const string oldFile = source + "/original.pdf";
            const string localFile = target + "/original.pdf";
            const string otherFile = newRoot + "/unmatched.txt";
            RemoteDirectorySnapshot library = RemoteDirectory("Library");
            RemoteDirectorySnapshot previous = RemoteDirectory(oldRoot, library.Node.Id);
            RemoteDirectorySnapshot current = RemoteDirectory(newRoot);
            RemoteDirectorySnapshot oldSection = RemoteDirectory(oldRoot + "/Section", previous.Node.Id);
            RemoteDirectorySnapshot section = RemoteDirectory(newRoot + "/Section", current.Node.Id);
            RemoteDirectorySnapshot original = RemoteDirectory(source, oldSection.Node.Id);
            RemoteDirectorySnapshot replacement = RemoteDirectory(target, section.Node.Id);
            RemoteDirectorySnapshot independent = RemoteDirectory("Bookshelf");
            NodeFileManifestDto file = RemoteFile(oldFile, HashText("old"), sizeBytes: 3);
            file.NodeId = original.Node.Id;
            NodeFileManifestDto incoming = RemoteFile(download, HashText("new"), sizeBytes: 3);
            RemoteTreeSnapshot tree = originalInCloud ? RemoteTree(incoming, file) : RemoteTree(incoming);
            tree.Directories.AddRange([library, current, section, replacement, independent]);
            RemoteDirectorySnapshot[] oldFolders = [previous, oldSection, original];
            SqliteSyncStateStore store = new(_databasePath);
            foreach (RemoteDirectorySnapshot folder in tree.Directories.Concat(oldFolders))
            {
                await InsertDirectoryBaselineAsync(store, folder.RelativePath, folder.Node);
            }
            await InsertPlaceholderBaselineAsync(store, oldFile, file);
            if (originalInCloud)
            {
                tree.Directories.AddRange(oldFolders);
            }
            FakeLocalFileScanner scanner = new(CloudFilesPlaceholderLocal(localFile, file.SizeBytes),
                LocalFile(otherFile, "pending"), LocalFile(upload, "independent"));
            scanner.Directories.AddRange([LocalDirectory("Library"), LocalDirectory(newRoot),
                LocalDirectory(section.RelativePath), LocalDirectory(target), LocalDirectory("Bookshelf")]);
            DirectoryIdentityPlaceholderWriter writer = new(new Dictionary<string, Guid>
            {
                [target] = original.Node.Id,
                [newRoot] = current.Node.Id,
                [section.RelativePath] = section.Node.Id,
            });
            FakeRemoteFileSynchronizer files = new();
            FakeRemoteDirectorySynchronizer folders = new();
            DescendantPathRemoteTreeCrawler crawler = new(tree);
            SyncEngine engine = new(scanner, crawler, files, store,
                remoteDirectories: folders, remoteFilePlaceholderWriter: writer);
            string[] changes = [oldRoot, target, localFile, otherFile, upload, download];
            SyncRunOptions options = new()
            {
                Scope = full ? SyncRunScope.ForFull(changes, [oldRoot], [])
                    : SyncRunScope.ForLocalChangedPaths(changes, [oldRoot]),
            };
            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles), options);
            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.True);
                Assert.That(result.ActionRequiredMessage, Does.Contain(oldRoot).And.Contain(newRoot));
                Assert.That(files.Uploads.Select(call => call.RelativePath), Is.EqualTo(new[] { upload }));
                Assert.That(writer.Requests.Select(item => item.RelativePath), Is.EqualTo(new[] { download }));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Moves, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
                Assert.That(folders.Creates, Is.Empty);
                Assert.That(folders.DirectoryMoves, Is.Empty);
                Assert.That(folders.Renames, Is.Empty);
                Assert.That(folders.Deletes, Is.Empty);
                Assert.That(crawler.FullCrawlCalls, Is.EqualTo(full ? 1 : 0));
            });
            SqliteSyncStateStore reopened = new(_databasePath);
            Assert.That((await reopened.GetAsync("pair-a", oldFile))?.RemoteFileId, Is.EqualTo(file.Id));
            Assert.That((await reopened.GetAsync("pair-a", source))?.RemoteNodeId, Is.EqualTo(original.Node.Id));
            Assert.That((await reopened.GetAsync("pair-a", target))?.RemoteNodeId, Is.EqualTo(replacement.Node.Id));
            Assert.That(await reopened.GetAsync("pair-a", otherFile), Is.Null);
            Assert.That(await reopened.GetAsync("pair-a", localFile), Is.Null);
            Assert.That((await reopened.GetAsync("pair-a", download))?.RemoteFileId, Is.EqualTo(incoming.Id));
            Assert.That((await reopened.GetAsync("pair-a", upload))?.RemoteFileId, Is.Not.Null);
        }
    }
}
