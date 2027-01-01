// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task MissingOnlineOnlyFiles_RecheckNeverSubstitutesForADeleteEvent()
        {
            const string path = "lesson.mp4";
            NodeFileManifestDto remote = RemoteFile(path, HashText("video"), sizeBytes: 1024);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, path, remote);
            FakeLocalFileScanner scanner = new();
            PathOnlyRemoteTreeCrawler crawler = new(RemoteTree(remote));
            FakeRemoteFileSynchronizer files = new();
            FakeRemoteFilePlaceholderWriter writer = new();
            SyncEngine engine = new(scanner, crawler, files, store, remoteFilePlaceholderWriter: writer);
            SyncPair pair = Pair(SyncPairMaterializationMode.WindowsVirtualFiles);

            SyncRunResult first = await engine.RunOnceAsync(pair, new SyncRunOptions { MaximumStoredResultActivities = 0 });
            SyncRunOptions recheck = new()
            {
                Scope = SyncRunScope.ForMissingOnlineOnlyFiles(first.MissingOnlineOnlyPaths),
                RestoreUnexpectedlyMissingItems = true,
                DeleteRemotePermanently = true,
            };
            SyncRunResult unresolved = await engine.RunOnceAsync(pair, recheck);
            SyncStateEntry? original = await store.GetAsync(pair.SyncPairId, path);
            Assert.Multiple(() =>
            {
                Assert.That(first.Activities, Is.Empty);
                Assert.That(first.IsActivityListTruncated, Is.True);
                Assert.That(first.MissingOnlineOnlyPaths, Is.EqualTo(new[] { path }));
                Assert.That(unresolved.RequiresUserAction, Is.True);
                Assert.That(unresolved.ActionRequiredMessage, Does.Contain(path));
                Assert.That(unresolved.MissingOnlineOnlyPaths, Is.EqualTo(new[] { path }));
                Assert.That(original?.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(crawler.FullCrawlCalls, Is.EqualTo(1));
                Assert.That(crawler.PathCrawlCalls, Is.Zero);
                Assert.That(scanner.PathLookupCalls, Is.EqualTo(1));
                Assert.That(scanner.ContentHashCalls, Is.Zero);
                Assert.That(writer.Requests, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
            });

            await engine.RunOnceAsync(pair, new SyncRunOptions
            {
                Scope = SyncRunScope.ForLocalChangedPaths([path], [path]),
            });
            SyncRunResult resolved = await engine.RunOnceAsync(pair, recheck);
            Assert.Multiple(() =>
            {
                Assert.That(resolved.RequiresUserAction, Is.False);
                Assert.That(files.Deletes, Is.EqualTo(new[] { (remote.Id, false, remote.ETag) }));
                Assert.That(crawler.FullCrawlCalls, Is.EqualTo(1));
                Assert.That(crawler.PathCrawlCalls, Is.EqualTo(1));
                Assert.That(writer.Requests, Is.Empty);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task MissingOnlineOnlyFiles_RecoveryRestoresUnlessAMoveIsPossible(bool hasUnidentifiedPlaceholder)
        {
            const string path = "lesson.mp4";
            const string unidentified = "renamed.mp4";
            NodeFileManifestDto remote = RemoteFile(path, HashText("video"), sizeBytes: 1024);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertPlaceholderBaselineAsync(store, path, remote);
            IdentifiedPlaceholderWriter writer = new(new Dictionary<string, Guid>());
            FakeLocalFileScanner scanner = hasUnidentifiedPlaceholder
                ? new(CloudFilesPlaceholderLocal(unidentified, 1024))
                : new();
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(scanner, new PathOnlyRemoteTreeCrawler(RemoteTree(remote)), files, store,
                remoteFilePlaceholderWriter: writer);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { RestoreUnexpectedlyMissingItems = true });

            string[] expectedDeferred = hasUnidentifiedPlaceholder ? [path] : [];
            string[] expectedRestored = hasUnidentifiedPlaceholder ? [] : [path];
            Assert.Multiple(() =>
            {
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(expectedDeferred));
                Assert.That(writer.Requests.Select(request => request.RelativePath), Is.EqualTo(expectedRestored));
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task MissingHydratedFile_RecoveryRestoresUnlessDeletionWasObserved(bool deletionObserved)
        {
            const string path = "opened.mp4";
            NodeFileManifestDto remote = RemoteFile(path, HashText("video"), sizeBytes: 1024);
            SqliteSyncStateStore store = new(_databasePath);
            await InsertBaselineAsync(store, path, remote.ContentHash!, remote, remote.SizeBytes);
            IdentifiedPlaceholderWriter writer = new(new Dictionary<string, Guid>());
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(new FakeLocalFileScanner(), new PathOnlyRemoteTreeCrawler(RemoteTree(remote)), files, store,
                remoteFilePlaceholderWriter: writer);
            string[] deletedPaths = deletionObserved ? [path] : [];

            await engine.RunOnceAsync(
                Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForFull(deletedPaths, deletedPaths, []),
                    RestoreUnexpectedlyMissingItems = true,
                });

            string[] expectedRestored = deletionObserved ? [] : [path];
            Assert.Multiple(() =>
            {
                Assert.That(writer.Requests.Select(request => request.RelativePath), Is.EqualTo(expectedRestored));
                Assert.That(files.Deletes, Has.Count.EqualTo(deletedPaths.Length));
                Assert.That(files.Uploads, Is.Empty);
            });
        }

        [Test]
        public async Task MissingOnlineOnlyFiles_RecheckOnlyClearsVerifiedPaths()
        {
            const string restored = "Media/lesson.mp4";
            const string replaced = "Media/replaced.mp4";
            const string local = "Media/local.mp4";
            const string absent = "Media/missing.mp4";
            string[] paths = [restored, replaced, local, absent];
            SqliteSyncStateStore store = new(_databasePath);
            Dictionary<string, Guid> identities = new();
            foreach (string path in paths)
            {
                NodeFileManifestDto remote = RemoteFile(path, HashText(path), sizeBytes: 100);
                await InsertPlaceholderBaselineAsync(store, path, remote);
                identities[path] = remote.Id;
            }
            identities[replaced] = Guid.NewGuid();
            IdentifiedPlaceholderWriter writer = new(identities);
            FakeLocalFileScanner scanner = new(
                CloudFilesPlaceholderLocal(restored, 100),
                CloudFilesPlaceholderLocal(replaced, 100),
                LocalFile(local, "unrelated"));
            PathOnlyRemoteTreeCrawler crawler = new(RemoteTree());
            FakeRemoteFileSynchronizer files = new();
            SyncEngine engine = new(scanner, crawler, files, store, remoteFilePlaceholderWriter: writer);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles),
                new SyncRunOptions { Scope = SyncRunScope.ForMissingOnlineOnlyFiles(paths) });

            Assert.Multiple(() =>
            {
                Assert.That(result.MissingOnlineOnlyPaths, Is.EquivalentTo(new[] { replaced, local, absent }));
                Assert.That(result.Activities.Select(activity => activity.RelativePath), Is.EquivalentTo(result.MissingOnlineOnlyPaths));
                Assert.That(scanner.ScanCalls, Is.Zero);
                Assert.That(scanner.ContentHashCalls, Is.Zero);
                Assert.That(crawler.FullCrawlCalls, Is.Zero);
                Assert.That(crawler.PathCrawlCalls, Is.Zero);
                Assert.That(writer.Requests, Is.Empty);
                Assert.That(files.Deletes, Is.Empty);
                Assert.That(files.Uploads, Is.Empty);
                Assert.That(files.DownloadCalls, Is.Empty);
            });
        }
    }
}
