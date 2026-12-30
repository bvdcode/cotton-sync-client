// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Security.Cryptography;
using System.Text;
using Cotton.Sync.Cli.Tests.TestSupport;

namespace Cotton.Sync.Cli.Tests
{
    public partial class SyncCliCommandRunnerTests
    {
        [TestCase(1, 0)]
        [TestCase(int.MaxValue, 1)]
        public async Task SyncOnce_RetriesRejectedUploadWithoutReportingFalseSuccess(int rejections, int expectedExitCode)
        {
            string localRoot = Path.Combine(_tempDirectory, "local-rejected-upload");
            Directory.CreateDirectory(localRoot);
            const string relativePath = "hello.txt";
            byte[] content = Encoding.UTF8.GetBytes("hello from sync cli");
            await File.WriteAllBytesAsync(Path.Combine(localRoot, relativePath), content);
            Guid remoteRootId = Guid.Parse("11111111-1111-1111-1111-111111111111");
            SyncOnceUploadServerHandler handler = new(
                remoteRootId,
                relativePath,
                Convert.ToHexStringLower(SHA256.HashData(content)),
                content,
                chunkUploadRejectionsBeforeSuccess: rejections);
            using HttpClient httpClient = new(handler);
            using StringWriter output = new();
            using StringWriter error = new();

            int exitCode = await SyncCliCommandRunner.RunAsync(
                [
                    "sync-once",
                    "--server",
                    "cotton.test",
                    "--username",
                    "testuser",
                    "--password",
                    "testpassword",
                    "--local-root",
                    localRoot,
                    "--remote-root",
                    remoteRootId.ToString("D"),
                    "--sync-pair",
                    Guid.NewGuid().ToString("D"),
                    "--database",
                    Path.Combine(_tempDirectory, "rejected-upload.db"),
                ],
                output,
                error,
                httpClient);

            string text = output.ToString();
            Assert.Multiple(() =>
            {
                Assert.That(exitCode, Is.EqualTo(expectedExitCode));
                Assert.That(text, Does.Contain("Retrying attempt 2 of 3"));
                Assert.That(text.Contains("Uploaded hello.txt", StringComparison.Ordinal), Is.EqualTo(expectedExitCode == 0));
            });
        }
    }
}
