// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [Test]
        public async Task RunOnceAsync_DownloadDefersWhenTargetBecomesDirectory()
        {
            const string relativePath = "Documents/report.txt";
            const string originalContent = "original";
            const string remoteContent = "remote update";
            WriteFile(relativePath, originalContent);
            LocalFileSnapshot local = LocalFile(relativePath, originalContent);
            NodeFileManifestDto baselineRemote = RemoteFile(relativePath, HashText(originalContent), sizeBytes: originalContent.Length);
            NodeFileManifestDto remote = RemoteFile(
                relativePath,
                HashText(remoteContent),
                baselineRemote.Id,
                sizeBytes: remoteContent.Length);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = System.Text.Encoding.UTF8.GetBytes(remoteContent) },
            };
            SqliteSyncStateStore stateStore = new(_databasePath);
            await InsertBaselineAsync(stateStore, relativePath, local.ContentHash, baselineRemote, local.SizeBytes);
            SyncEngine engine = new(
                new FakeLocalFileScanner(local),
                new FakeRemoteTreeCrawler(RemoteTree(remote)),
                remoteFiles,
                stateStore,
                new DirectoryReplacingWriter());

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            string nestedPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar), "local-edit.txt");
            Assert.Multiple(() =>
            {
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { relativePath }));
                Assert.That(remoteFiles.Uploads, Is.Empty);
                Assert.That(remoteFiles.Deletes, Is.Empty);
                Assert.That(Directory.Exists(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar))), Is.True);
                Assert.That(File.ReadAllText(nestedPath), Is.EqualTo("local edit"));
                Assert.That(entry?.LocalContentHash, Is.EqualTo(local.ContentHash));
                Assert.That(entry?.RemoteContentHash, Is.EqualTo(local.ContentHash));
            });
        }

        private class DirectoryReplacingWriter : ILocalFileSyncWriter
        {
            private readonly AtomicLocalFileSyncWriter _inner = new();

            public async Task<LocalFileWriteResult> WriteFileAsync(
                string rootPath,
                string relativePath,
                Func<Stream, CancellationToken, Task> writeContentAsync,
                DateTime? lastWriteUtc = null,
                string? expectedLocalContentHash = null,
                CancellationToken cancellationToken = default)
            {
                string targetPath = Path.Combine(rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
                return await _inner.WriteFileAsync(
                    rootPath,
                    relativePath,
                    async (stream, token) =>
                    {
                        File.Delete(targetPath);
                        Directory.CreateDirectory(targetPath);
                        await File.WriteAllTextAsync(Path.Combine(targetPath, "local-edit.txt"), "local edit", token);
                        await writeContentAsync(stream, token);
                    },
                    lastWriteUtc,
                    expectedLocalContentHash,
                    cancellationToken);
            }

            public Task DeleteFileAsync(string rootPath, string relativePath, LocalFileSnapshot? expectedLocalFile,
                CancellationToken cancellationToken = default)
                => _inner.DeleteFileAsync(rootPath, relativePath, expectedLocalFile, cancellationToken);

            public Task MoveFileAsync(string rootPath, string sourceRelativePath, string targetRelativePath,
                CancellationToken cancellationToken = default)
                => _inner.MoveFileAsync(rootPath, sourceRelativePath, targetRelativePath, cancellationToken);

            public Task CreateDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
                => _inner.CreateDirectoryAsync(rootPath, relativePath, cancellationToken);

            public Task MoveDirectoryAsync(string rootPath, string sourceRelativePath, string targetRelativePath,
                CancellationToken cancellationToken = default)
                => _inner.MoveDirectoryAsync(rootPath, sourceRelativePath, targetRelativePath, cancellationToken);

            public Task DeleteDirectoryAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default)
                => _inner.DeleteDirectoryAsync(rootPath, relativePath, cancellationToken);

            public string CreateConflictRelativePath(string rootPath, string relativePath, DateTime timestampUtc)
                => _inner.CreateConflictRelativePath(rootPath, relativePath, timestampUtc);
        }
    }
}
