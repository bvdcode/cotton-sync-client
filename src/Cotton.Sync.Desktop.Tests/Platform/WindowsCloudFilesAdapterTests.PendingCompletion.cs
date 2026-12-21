// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesAdapterTests
    {
        [TestCase("available", true)]
        [TestCase("online-only", true)]
        [TestCase("empty", true)]
        [TestCase("pending", false)]
        [TestCase("untracked", false)]
        [TestCase("missing", false)]
        [TestCase("wrong kind", false)]
        [TestCase("foreign", false)]
        [TestCase("ordinary", false)]
        [TestCase("inaccessible", false)]
        [TestCase("pinned online-only", false)]
        [TestCase("parent changed", false)]
        [TestCase("child replaced", false)]
        [TestCase("partial directory", false)]
        public async Task FinalizeTrackedDirectory_ChecksChildrenBeforeClearingPendingState(string scenario, bool expected)
        {
            string root = Path.Combine(_tempDirectory, "root");
            string directory = Directory.CreateDirectory(Path.Combine(root, "Reports")).FullName;
            string file = Path.Combine(directory, "Summary.pdf");
            RemoteDirectoryMaterializationRequest request = CreateDirectoryRequest(root, "Reports");
            SqliteSyncStateStore store = new(Path.Combine(_tempDirectory, "state.sqlite"));
            await store.UpsertAsync(new SyncStateEntry
            {
                SyncPairId = request.SyncPairId, RelativePath = request.RelativePath,
                Kind = SyncEntryKind.Directory, RemoteNodeId = request.RemoteDirectory.Id,
            });
            FakeCloudFilesNativeApi native = new();
            TrackExistingDirectoryPlaceholder(native, directory, request);
            if (scenario == "partial directory")
            {
                native.InitialPlaceholderState |= WindowsCloudFilesPlaceholderState.Partial;
            }
            await File.WriteAllTextAsync(Path.Combine(directory, "desktop.ini"), "ignored");
            if (scenario != "empty")
            {
                await PrepareDirectChildAsync(scenario, file, store, native, request);
            }

            RecordingShellChangeNotifier shell = new();
            WindowsCloudFilesDiagnostics diagnostics = new();
            WindowsCloudFilesAdapter adapter = new(CreatePolicy(), native, shellChangeNotifier: shell, diagnostics: diagnostics,
                isReparsePoint: _ => true, isCloudFilesReparsePoint: path => path != file || scenario != "ordinary",
                readFileAttributes: path =>
                {
                    if (path == file && scenario == "parent changed")
                    {
                        TrackExistingDirectoryPlaceholder(native, directory, CreateDirectoryRequest(root, "Other"));
                    }
                    if (path == file && scenario == "inaccessible")
                    {
                        throw new UnauthorizedAccessException();
                    }
                    if (path == file && scenario == "pinned online-only")
                    {
                        return FileAttributes.Offline | (FileAttributes)0x00080000;
                    }
                    return File.GetAttributes(path);
                });
            string[] previouslyInSync = [.. native.InSyncPaths];
            bool completed = await adapter.FinalizeTrackedDirectoryAsync(request, store, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(completed, Is.EqualTo(expected));
                Assert.That(native.InSyncPaths, Is.EqualTo(expected ? previouslyInSync.Append(directory) : previouslyInSync));
                Assert.That(shell.DirectoryUpdates, Is.EqualTo(expected ? new[] { directory } : Array.Empty<string>()));
                Assert.That(shell.ItemUpdates, Is.Empty);
                Assert.That(native.PinStates, Is.Empty);
                Assert.That(native.UpdatedPlaceholders, Is.Empty);
                Assert.That(native.IdentityUpdatedPaths, Is.Empty);
                Assert.That(native.HydratedPaths, Is.Empty);
                Assert.That(diagnostics.Snapshot().Single(item => item.Operation == "convert-directory-placeholder").Status,
                    Is.EqualTo(expected ? "completed" : "skipped-pending"));
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task FinalizeTrackedDirectory_RequiresInSyncChildDirectory(bool inSync)
        {
            string root = Path.Combine(_tempDirectory, "root");
            string directory = Directory.CreateDirectory(Path.Combine(root, "Reports")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(directory, "Archive")).FullName;
            RemoteDirectoryMaterializationRequest parent = CreateDirectoryRequest(root, "Reports");
            RemoteDirectoryMaterializationRequest nested = CreateDirectoryRequest(root, "Reports/Archive");
            nested.RemoteDirectory.Id = Guid.NewGuid();
            SqliteSyncStateStore store = new(Path.Combine(_tempDirectory, "state.sqlite"));
            FakeCloudFilesNativeApi native = new();
            foreach (RemoteDirectoryMaterializationRequest folder in new[] { parent, nested })
            {
                await store.UpsertAsync(new SyncStateEntry
                {
                    SyncPairId = folder.SyncPairId, RelativePath = folder.RelativePath,
                    Kind = SyncEntryKind.Directory, RemoteNodeId = folder.RemoteDirectory.Id,
                });
                TrackExistingDirectoryPlaceholder(native, Path.GetFullPath(Path.Combine(root, folder.RelativePath)), folder);
            }

            if (inSync)
            {
                native.InSyncPaths.Add(child);
            }
            WindowsCloudFilesAdapter adapter = new(CreatePolicy(), native,
                isReparsePoint: _ => true, isCloudFilesReparsePoint: _ => true);
            bool completed = await adapter.FinalizeTrackedDirectoryAsync(parent, store, CancellationToken.None);
            Assert.That(completed, Is.EqualTo(inSync));
            Assert.That(native.InSyncPaths, Is.EqualTo(inSync ? new[] { child, directory } : Array.Empty<string>()));
        }

        private static async Task PrepareDirectChildAsync(string scenario, string file, SqliteSyncStateStore store,
            FakeCloudFilesNativeApi native, RemoteDirectoryMaterializationRequest request)
        {
            const string childPath = "Reports/Summary.pdf";
            if (scenario != "untracked")
            {
                SyncStateEntry entry = CreateUploadedFileState(CreateSyncPair(request.LocalRootPath), childPath);
                if (scenario == "child replaced")
                {
                    entry.RemoteFileId = Guid.NewGuid();
                }
                if (scenario == "wrong kind")
                {
                    entry.Kind = SyncEntryKind.Directory;
                }
                await store.UpsertAsync(entry);
            }
            if (scenario == "missing")
            {
                return;
            }

            await File.WriteAllTextAsync(file, "data");
            string pair = scenario == "foreign" ? Guid.NewGuid().ToString("D") : request.SyncPairId;
            TrackExistingFilePlaceholder(native, file, CreateRequest(request.LocalRootPath, childPath, pair));
            if (scenario != "pending")
            {
                native.InSyncPaths.Add(file);
            }
            if (scenario == "online-only")
            {
                native.PlaceholderStates[file] = native.InSyncStateAfterSet | WindowsCloudFilesPlaceholderState.Partial;
            }
        }
    }
}
