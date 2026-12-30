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
        public async Task RunOnceAsync_TransfersThreeMegabyteBinaryBothWaysWithoutChangingBytes()
        {
            const int contentLength = 3 * 1024 * 1024;
            byte[] remoteContent = CreatePatternedBytes(contentLength, 17);
            byte[] localContent = CreatePatternedBytes(contentLength, 83);
            const string remotePath = "binary/remote.bin";
            const string localPath = "binary/local.bin";
            string localFullPath = Path.Combine(_root, localPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(localFullPath)!);
            await File.WriteAllBytesAsync(localFullPath, localContent);

            LocalFileSnapshot local = new LocalFileSnapshot
            {
                RelativePath = localPath,
                FullPath = localFullPath,
                ContentHash = Hash(localContent),
                SizeBytes = localContent.Length,
                LastWriteUtc = new DateTime(2026, 6, 2, 13, 0, 0, DateTimeKind.Utc),
            };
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
                Assert.That(File.ReadAllBytes(Path.Combine(_root, remotePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo(remoteContent));
                Assert.That(remoteFiles.Uploads, Has.Count.EqualTo(1));
                Assert.That(remoteFiles.Uploads[0].LocalFile.ContentHash, Is.EqualTo(Hash(localContent)));
                Assert.That(remoteFiles.Uploads[0].LocalFile.SizeBytes, Is.EqualTo(contentLength));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EquivalentTo(new[]
                {
                    SyncActivityKind.Downloaded,
                    SyncActivityKind.Uploaded,
                }));
                Assert.That(state, Has.Count.EqualTo(2));
            });
        }

        private static byte[] CreatePatternedBytes(int length, byte seed)
        {
            byte[] content = new byte[length];
            for (int index = 0; index < content.Length; index++)
            {
                content[index] = (byte)(seed + index % 251);
            }

            return content;
        }
    }
}
