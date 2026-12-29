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
        public async Task RunOnceAsync_SynchronizesNestedRemoteAndLocalTreesInOnePass()
        {
            const string remotePath = "nested/remote/deep.txt";
            const string localPath = "nested/local/deep.txt";
            byte[] remoteContent = System.Text.Encoding.UTF8.GetBytes("nested remote content");
            LocalFileSnapshot local = LocalFile(localPath, "nested local content");
            NodeFileManifestDto remote = RemoteFile(remotePath, Hash(remoteContent), sizeBytes: remoteContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new FakeRemoteFileSynchronizer();
            remoteFiles.Downloads[remote.Id] = remoteContent;
            SyncEngine engine = CreateEngine(
                new FakeLocalFileScanner(local),
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);

            SyncRunResult result = await engine.RunOnceAsync(Pair());
            IReadOnlyList<SyncStateEntry> state = await stateStore.LoadPairAsync("pair-a");

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, remotePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("nested remote content"));
                Assert.That(remoteFiles.Uploads.Select(upload => upload.RelativePath), Is.EqualTo(new[] { localPath }));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EquivalentTo(new[]
                {
                    SyncActivityKind.Downloaded,
                    SyncActivityKind.Uploaded,
                }));
                Assert.That(state.Select(entry => entry.RelativePath), Is.EquivalentTo(new[] { remotePath, localPath }));
            });
        }
    }
}
