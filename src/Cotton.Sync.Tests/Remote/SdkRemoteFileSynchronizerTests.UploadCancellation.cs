// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;

namespace Cotton.Sync.Tests.Remote
{
    public partial class SdkRemoteFileSynchronizerTests
    {
        [Test]
        public async Task UploadFileAsync_CancellationStopsParallelChunkTransfersBeforeFileCommit()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("abcdefghijklmnopqrstuvwxyz0123456789");
            LocalFileSnapshot local = WriteLocalFile("Docs/parallel-cancelled.bin", bytes);
            FakeCottonCloudClient client = new FakeCottonCloudClient(chunkSizeBytes: 4);
            string firstBlockedHash = Hash(bytes[..4].ToArray());
            string secondBlockedHash = Hash(bytes[4..8].ToArray());
            client.ChunksClient.BlockUpload(firstBlockedHash);
            client.ChunksClient.BlockUpload(secondBlockedHash);
            SdkRemoteFileSynchronizer synchronizer = new SdkRemoteFileSynchronizer(
                client,
                new SdkRemoteFileSynchronizerOptions { MaxConcurrentChunkUploads = 3 });
            using CancellationTokenSource cancellation = new CancellationTokenSource();

            Task<NodeFileManifestDto> upload = synchronizer.UploadFileAsync(
                _rootNodeId,
                local.RelativePath,
                local,
                cancellationToken: cancellation.Token);
            await client.ChunksClient.WaitForUploadAttemptAsync(firstBlockedHash);
            await client.ChunksClient.WaitForUploadAttemptAsync(secondBlockedHash);

            await cancellation.CancelAsync();

            Assert.CatchAsync<OperationCanceledException>(async () => await upload.WaitAsync(TestTimeouts.Completion));
            Assert.Multiple(() =>
            {
                Assert.That(client.ChunksClient.MaxConcurrentOperations, Is.GreaterThanOrEqualTo(2));
                Assert.That(client.FilesClient.CreateRequests, Is.Empty);
                Assert.That(client.FilesClient.UpdateRequests, Is.Empty);
                Assert.That(client.ChunksClient.UploadedChunks, Has.Count.LessThan(bytes.Length / 4));
            });
        }
    }
}
