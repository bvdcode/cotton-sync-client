using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_WithWindowsVirtualFilesUploadsCopiedHydratedFileWithoutMovingSource()
        {
            const string sourcePath = "Library/original.txt";
            const string copyPath = "Library/copy.txt";
            const string content = "copied hydrated content";

            WriteFile(sourcePath, content);
            WriteFile(copyPath, content);
            LocalFileSnapshot source = LocalFile(sourcePath, content);
            source.IsCloudFilesPlaceholder = true;
            source.IsCloudFilesOnlineOnlyPlaceholder = false;
            LocalFileSnapshot copy = LocalFile(copyPath, content);
            NodeFileManifestDto remote = RemoteFile(sourcePath, source.ContentHash, sizeBytes: source.SizeBytes);
            FakeRemoteFileSynchronizer remoteFiles = new FakeRemoteFileSynchronizer();
            FakeRemoteFilePlaceholderWriter placeholderWriter = new FakeRemoteFilePlaceholderWriter();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(source, copy),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore,
                remoteFilePlaceholderWriter: placeholderWriter);
            await InsertPlaceholderBaselineAsync(
                stateStore,
                sourcePath,
                remote,
                SyncPlaceholderHydrationState.Hydrated);
            SyncStateEntry sourceBaseline = (await stateStore.GetAsync("pair-a", sourcePath))!;
            sourceBaseline.LocalContentHash = source.ContentHash;
            sourceBaseline.LocalLastWriteUtc = source.LastWriteUtc;
            sourceBaseline.LocalSizeBytes = source.SizeBytes;
            await stateStore.UpsertAsync(sourceBaseline);

            SyncRunResult result = await engine.RunOnceAsync(Pair(SyncPairMaterializationMode.WindowsVirtualFiles));

            SyncStateEntry? sourceState = await stateStore.GetAsync("pair-a", sourcePath);
            SyncStateEntry? copyState = await stateStore.GetAsync("pair-a", copyPath);
            Assert.Multiple(() =>
            {
                Assert.That(remoteFiles.Moves, Is.Empty);
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { copyPath }));
                Assert.That(remoteFiles.DownloadCalls, Is.Empty);
                Assert.That(placeholderWriter.Requests, Is.Empty);
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EquivalentTo(new[]
                {
                    SyncActivityKind.Uploaded,
                    SyncActivityKind.Converged,
                }));
                Assert.That(sourceState, Is.Not.Null);
                Assert.That(sourceState!.RemoteFileId, Is.EqualTo(remote.Id));
                Assert.That(sourceState.PlaceholderHydrationState, Is.EqualTo(SyncPlaceholderHydrationState.Hydrated));
                Assert.That(copyState, Is.Not.Null);
                Assert.That(copyState!.RemoteFileId, Is.Not.EqualTo(remote.Id));
                Assert.That(copyState.LocalContentHash, Is.EqualTo(copy.ContentHash));
            });
        }
    }
}
