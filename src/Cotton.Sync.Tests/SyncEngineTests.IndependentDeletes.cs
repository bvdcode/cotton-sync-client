// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_ContinuesIndependentDeletesAfterInsufficientStorageUploadFailure()
        {
            const string uploadPath = "0-upload.txt";
            NodeFileManifestDto firstDeleted = RemoteFile("1-deleted.txt", HashText("first"));
            NodeFileManifestDto secondDeleted = RemoteFile("2-deleted.txt", HashText("second"));
            LocalFileSnapshot upload = LocalFile(uploadPath, "new local content");
            FakeRemoteFileSynchronizer remoteFiles = new();
            remoteFiles.UploadFailureStatuses[uploadPath] = HttpStatusCode.InsufficientStorage;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(upload),
                RemoteTree(firstDeleted, secondDeleted),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertBaselineAsync(stateStore, firstDeleted.Metadata["relativePath"], firstDeleted.ContentHash!, firstDeleted);
            await InsertBaselineAsync(stateStore, secondDeleted.Metadata["relativePath"], secondDeleted.ContentHash!, secondDeleted);

            SyncRunResult result = await engine.RunOnceAsync(Pair());
            SyncStateEntry? uploadEntry = await stateStore.GetAsync("pair-a", uploadPath);
            SyncStateEntry? firstDeletedEntry = await stateStore.GetAsync("pair-a", firstDeleted.Metadata["relativePath"]);
            SyncStateEntry? secondDeletedEntry = await stateStore.GetAsync("pair-a", secondDeleted.Metadata["relativePath"]);

            Assert.Multiple(() =>
            {
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { uploadPath }));
                Assert.That(result.Activities.Single(activity => activity.RelativePath == uploadPath).Kind,
                    Is.EqualTo(SyncActivityKind.Skipped));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes.Select(delete => delete.NodeFileId),
                    Is.EqualTo(new[] { firstDeleted.Id, secondDeleted.Id }));
                Assert.That(uploadEntry, Is.Null);
                Assert.That(firstDeletedEntry, Is.Null);
                Assert.That(secondDeletedEntry, Is.Null);
            });
        }
    }
}
