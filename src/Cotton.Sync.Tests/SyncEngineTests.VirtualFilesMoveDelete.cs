// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(SyncPairMaterializationMode.FullMirror)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles)]
        public async Task RunOnceAsync_ProcessesLocalAndRemoteMovesAndDeletesTogether(
            SyncPairMaterializationMode materializationMode)
        {
            const string content = "A";
            const string localFilePath = "f1";
            const string localFileTargetPath = "f2";
            const string localNestedPath = "A/a1";
            const string localNestedTargetPath = "a1";
            const string remoteFilePath = "q1";
            const string remoteFileTargetPath = "q2";
            const string remoteNestedPath = "A/b1";
            const string remoteNestedTargetPath = "b1";
            const string localDeletedPath = "A/d1";
            const string remoteDeletedPath = "A/d2";
            Guid localFileId = Guid.NewGuid();
            Guid localNestedId = Guid.NewGuid();
            Guid remoteFileId = Guid.NewGuid();
            Guid remoteNestedId = Guid.NewGuid();
            Guid localDeletedId = Guid.NewGuid();
            Guid remoteDeletedId = Guid.NewGuid();
            RemoteDirectorySnapshot directory = RemoteDirectory("A");

            NodeFileManifestDto localFileBaseline = CreateRemote(localFilePath, localFileId);
            NodeFileManifestDto localNestedBaseline = CreateRemote(localNestedPath, localNestedId, directory.Node.Id);
            NodeFileManifestDto remoteFileBaseline = CreateRemote(remoteFilePath, remoteFileId);
            NodeFileManifestDto remoteNestedBaseline = CreateRemote(remoteNestedPath, remoteNestedId, directory.Node.Id);
            NodeFileManifestDto localDeletedBaseline = CreateRemote(localDeletedPath, localDeletedId, directory.Node.Id);
            NodeFileManifestDto remoteDeletedBaseline = CreateRemote(remoteDeletedPath, remoteDeletedId, directory.Node.Id);

            LocalFileSnapshot CreateLocal(string relativePath)
            {
                if (materializationMode == SyncPairMaterializationMode.WindowsVirtualFiles)
                {
                    WriteFile(relativePath, string.Empty);
                    LocalFileSnapshot placeholder = CloudFilesPlaceholderLocal(relativePath, content.Length);
                    placeholder.LastWriteUtc = new DateTime(2026, 6, 2, 12, 30, 0, DateTimeKind.Utc);
                    return placeholder;
                }

                WriteFile(relativePath, content);
                return LocalFile(relativePath, content);
            }

            LocalFileSnapshot[] localFiles =
            [
                CreateLocal(localFileTargetPath),
                CreateLocal(localNestedTargetPath),
                CreateLocal(remoteFilePath),
                CreateLocal(remoteNestedPath),
                CreateLocal(remoteDeletedPath),
            ];
            FakeLocalFileScanner scanner = new(localFiles);
            scanner.Directories.Add(LocalDirectory("A"));
            NodeFileManifestDto remoteLocalFile = CreateRemote(localFilePath, localFileId);
            NodeFileManifestDto remoteLocalNested = CreateRemote(localNestedPath, localNestedId, directory.Node.Id);
            NodeFileManifestDto remoteMovedFile = CreateRemote(remoteFileTargetPath, remoteFileId);
            NodeFileManifestDto remoteMovedNested = CreateRemote(remoteNestedTargetPath, remoteNestedId, directory.Node.Id);
            NodeFileManifestDto remoteLocalDeleted = CreateRemote(localDeletedPath, localDeletedId, directory.Node.Id);
            RemoteTreeSnapshot remoteTree = RemoteTree(
                remoteLocalFile,
                remoteLocalNested,
                remoteMovedFile,
                remoteMovedNested,
                remoteLocalDeleted);
            remoteTree.Directories.Add(directory);
            FakeRemoteFileSynchronizer remoteFiles = new();
            FakeRemoteFilePlaceholderWriter? placeholders = materializationMode switch
            {
                SyncPairMaterializationMode.FullMirror => null,
                SyncPairMaterializationMode.WindowsVirtualFiles => new IdentifiedPlaceholderWriter(
                    new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
                    {
                        [localFilePath] = localFileId,
                        [localFileTargetPath] = localFileId,
                        [localNestedPath] = localNestedId,
                        [localNestedTargetPath] = localNestedId,
                        [remoteFilePath] = remoteFileId,
                        [remoteFileTargetPath] = remoteFileId,
                        [remoteNestedPath] = remoteNestedId,
                        [remoteNestedTargetPath] = remoteNestedId,
                        [remoteDeletedPath] = remoteDeletedId,
                    }),
                _ => throw new ArgumentOutOfRangeException(nameof(materializationMode), materializationMode, null),
            };
            ILocalFileSyncWriter? localWriter = materializationMode == SyncPairMaterializationMode.WindowsVirtualFiles
                ? new MixedLocalWriter(localFiles)
                : null;
            SqliteSyncStateStore stateStore = new(_databasePath);
            SyncEngine engine = new(
                scanner,
                new FakeRemoteTreeCrawler(remoteTree),
                remoteFiles,
                stateStore,
                localWriter: localWriter,
                remoteFilePlaceholderWriter: placeholders);
            NodeFileManifestDto[] baselines =
            [
                localFileBaseline,
                localNestedBaseline,
                remoteFileBaseline,
                remoteNestedBaseline,
                localDeletedBaseline,
                remoteDeletedBaseline,
            ];
            foreach (NodeFileManifestDto baseline in baselines)
            {
                if (materializationMode == SyncPairMaterializationMode.WindowsVirtualFiles)
                {
                    await InsertPlaceholderBaselineAsync(stateStore, baseline.Metadata["relativePath"], baseline);
                }
                else
                {
                    await InsertBaselineAsync(stateStore, baseline.Metadata["relativePath"], baseline.ContentHash, baseline, baseline.SizeBytes);
                }
            }
            await InsertDirectoryBaselineAsync(stateStore, directory.RelativePath, directory.Node);

            SyncRunResult result = await engine.RunOnceAsync(
                Pair(materializationMode),
                new SyncRunOptions
                {
                    Scope = SyncRunScope.ForFull(
                        [
                            localFilePath, localFileTargetPath, localNestedPath, localNestedTargetPath,
                            remoteFilePath, remoteFileTargetPath, remoteNestedPath, remoteNestedTargetPath,
                            localDeletedPath, remoteDeletedPath,
                        ],
                        [localDeletedPath],
                        [
                            new LocalPathRename(localFilePath, localFileTargetPath),
                            new LocalPathRename(localNestedPath, localNestedTargetPath),
                        ]),
                });

            Assert.Multiple(() =>
            {
                Assert.That(result.RequiresUserAction, Is.False, result.ActionRequiredMessage);
                Assert.That(remoteFiles.Moves.Select(move => move.RelativePath), Is.EquivalentTo(new[]
                {
                    localFileTargetPath, localNestedTargetPath,
                }));
                Assert.That(remoteFiles.Deletes.Select(delete => delete.NodeFileId), Does.Contain(localDeletedId));
                Assert.That(remoteFiles.Uploads, Is.Empty);
            });

            foreach ((string path, Guid remoteId) expected in new[]
            {
                (localFileTargetPath, localFileId),
                (localNestedTargetPath, localNestedId),
                (remoteFileTargetPath, remoteFileId),
                (remoteNestedTargetPath, remoteNestedId),
            })
            {
                SyncStateEntry? state = await stateStore.GetAsync("pair-a", expected.path);
                Assert.That(state?.RemoteFileId, Is.EqualTo(expected.remoteId), expected.path);
            }

            Assert.Multiple(() =>
            {
                Assert.That(File.Exists(Path.Combine(_root, localDeletedPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
                Assert.That(File.Exists(Path.Combine(_root, remoteDeletedPath.Replace('/', Path.DirectorySeparatorChar))), Is.False);
                Assert.That(placeholders is null || remoteFiles.DownloadCalls.Count == 0, Is.True);
            });
        }

        private NodeFileManifestDto CreateRemote(string relativePath, Guid id, Guid? nodeId = null)
        {
            NodeFileManifestDto remote = RemoteFile(relativePath, HashText("A"), id, sizeBytes: 1);
            remote.NodeId = nodeId ?? _remoteRootNodeId;
            return remote;
        }
    }
}
