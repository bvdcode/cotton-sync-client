// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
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
        public async Task RunOnceAsync_RemoteFileReplacesEmptyLocalDirectory()
        {
            const string relativePath = "Shared/item";
            string directoryPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directoryPath);
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(relativePath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("remote"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[] { SyncActivityKind.Downloaded }));
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.File));
                Assert.That(Directory.GetFiles(_root, "*Cotton conflict*", SearchOption.AllDirectories), Is.Empty);
            });
        }

        [Test]
        public async Task RunOnceAsync_RemoteFilePreservesNonEmptyLocalDirectoryAsConflict()
        {
            const string relativePath = "Shared/item";
            string directoryPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directoryPath);
            File.WriteAllText(Path.Combine(directoryPath, "local.txt"), "local");
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(relativePath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            string[] conflictDirectories = Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories);
            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("remote"));
                Assert.That(conflictDirectories, Has.Length.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(conflictDirectories[0], "local.txt")), Is.EqualTo("local"));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[]
                {
                    SyncActivityKind.Conflict,
                    SyncActivityKind.Downloaded,
                }));
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.File));
            });
        }

        [Test]
        public async Task RunOnceAsync_RemoteFileReplacesTrackedLocalDirectoryAndClearsDirectoryState()
        {
            const string relativePath = "Shared/item";
            string directoryPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directoryPath);
            File.WriteAllText(Path.Combine(directoryPath, "local.txt"), "local");
            RemoteDirectorySnapshot baselineDirectory = RemoteDirectory(relativePath);
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("remote"), sizeBytes: 6);
            FakeRemoteFileSynchronizer remoteFiles = new()
            {
                Downloads = { [remote.Id] = Encoding.UTF8.GetBytes("remote") },
            };
            FakeLocalFileScanner scanner = new();
            scanner.Directories.Add(LocalDirectory(relativePath));
            SyncEngine engine = CreateEngine(
                scanner,
                RemoteTree(remote),
                remoteFiles,
                out SqliteSyncStateStore stateStore);
            await InsertDirectoryBaselineAsync(stateStore, relativePath, baselineDirectory.Node);

            SyncRunResult result = await engine.RunOnceAsync(Pair());

            SyncStateEntry? entry = await stateStore.GetAsync("pair-a", relativePath);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar))), Is.EqualTo("remote"));
                Assert.That(Directory.GetDirectories(_root, "*Cotton conflict*", SearchOption.AllDirectories), Has.Length.EqualTo(1));
                Assert.That(result.Activities.Select(activity => activity.Kind), Is.EqualTo(new[]
                {
                    SyncActivityKind.Conflict,
                    SyncActivityKind.Downloaded,
                }));
                Assert.That(entry?.Kind, Is.EqualTo(SyncEntryKind.File));
            });
        }
    }
}
