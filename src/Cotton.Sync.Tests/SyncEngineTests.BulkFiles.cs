// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_DownloadsFortyRemoteFilesAndStoresEveryBaseline()
        {
            (NodeFileManifestDto[] remoteFiles, Dictionary<Guid, byte[]> contentById) = CreateBulkRemoteFiles();
            FakeRemoteFileSynchronizer remoteSynchronizer = new FakeRemoteFileSynchronizer();
            foreach ((Guid id, byte[] content) in contentById)
            {
                remoteSynchronizer.Downloads[id] = content;
            }

            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(),
                RemoteTree(remoteFiles),
                remoteSynchronizer,
                out SqliteSyncStateStore stateStore);

            SyncRunResult result = await engine.RunOnceAsync(Pair());
            IReadOnlyList<SyncStateEntry> state = await stateStore.LoadPairAsync("pair-a");

            Assert.Multiple(() =>
            {
                Assert.That(remoteSynchronizer.DownloadCalls, Has.Count.EqualTo(40));
                Assert.That(result.Activities, Has.Count.EqualTo(40));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.All.EqualTo(SyncActivityKind.Downloaded));
                Assert.That(state, Has.Count.EqualTo(40));
                foreach (NodeFileManifestDto remote in remoteFiles)
                {
                    string path = Path.Combine(_root, remote.Metadata["relativePath"].Replace('/', Path.DirectorySeparatorChar));
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(contentById[remote.Id]));
                    Assert.That(state.Any(entry => entry.RemoteFileId == remote.Id), Is.True);
                }
            });
        }

        [Test]
        public async Task RunOnceAsync_UploadsFortyLocalFilesAndStoresEveryBaseline()
        {
            LocalFileSnapshot[] localFiles = Enumerable.Range(1, 40)
                .Select(index => LocalFile($"bulk/local-{index:D2}.txt", $"local-content-{index:D2}"))
                .ToArray();
            FakeRemoteFileSynchronizer remoteSynchronizer = new FakeRemoteFileSynchronizer();
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(localFiles),
                EmptyRemoteTree(),
                remoteSynchronizer,
                out SqliteSyncStateStore stateStore);

            SyncRunResult result = await engine.RunOnceAsync(Pair());
            IReadOnlyList<SyncStateEntry> state = await stateStore.LoadPairAsync("pair-a");

            Assert.Multiple(() =>
            {
                Assert.That(remoteSynchronizer.Uploads, Has.Count.EqualTo(40));
                Assert.That(result.Activities, Has.Count.EqualTo(40));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.All.EqualTo(SyncActivityKind.Uploaded));
                Assert.That(state, Has.Count.EqualTo(40));
                Assert.That(
                    state.Select(entry => entry.RelativePath),
                    Is.EquivalentTo(localFiles.Select(file => file.RelativePath)));
            });
        }

        private (NodeFileManifestDto[] Files, Dictionary<Guid, byte[]> ContentById) CreateBulkRemoteFiles()
        {
            Dictionary<Guid, byte[]> contentById = new Dictionary<Guid, byte[]>();
            NodeFileManifestDto[] files = Enumerable.Range(1, 40)
                .Select(index =>
                {
                    byte[] content = Encoding.UTF8.GetBytes($"remote-content-{index:D2}");
                    NodeFileManifestDto file = RemoteFile(
                        $"bulk/remote-{index:D2}.txt",
                        Hash(content),
                        sizeBytes: content.Length);
                    contentById[file.Id] = content;
                    return file;
                })
                .ToArray();
            return (files, contentById);
        }
    }
}
