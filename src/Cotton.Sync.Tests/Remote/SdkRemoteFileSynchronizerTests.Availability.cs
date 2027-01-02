// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;

namespace Cotton.Sync.Tests.Remote
{
    public partial class SdkRemoteFileSynchronizerTests
    {
        [Test]
        public void UploadFileAsync_FileIsRenamedBeforeUpload_ReportsItAsUnavailable()
        {
            LocalFileSnapshot local = WriteLocalFile("Docs/file.txt", Encoding.UTF8.GetBytes("content"));
            File.Move(local.FullPath, Path.Combine(_root, "renamed.txt"));
            FakeCottonCloudClient client = new(chunkSizeBytes: 4);
            SdkRemoteFileSynchronizer synchronizer = new(client);

            LocalFileUnavailableException? exception = Assert.ThrowsAsync<LocalFileUnavailableException>(
                () => synchronizer.UploadFileAsync(_rootNodeId, local.RelativePath, local));

            Assert.Multiple(() =>
            {
                Assert.That(exception?.RelativePath, Is.EqualTo(local.RelativePath));
                Assert.That(client.FilesClient.CreateRequests, Is.Empty);
            });
        }
    }
}
