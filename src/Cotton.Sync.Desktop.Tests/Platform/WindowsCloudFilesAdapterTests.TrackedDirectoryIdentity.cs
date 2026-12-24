// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesAdapterTests
    {
        [TestCase("orphan", true)]
        [TestCase("still tracked", false)]
        [TestCase("unconfirmed target", false)]
        [TestCase("different target", false)]
        [TestCase("other pair", false)]
        [TestCase("other root", false)]
        public async Task FinalizeTrackedDirectory_ReplacesOnlyConfirmedOrphan(string scenario, bool repair)
        {
            const string previousPath = "Source/Projects";
            const string path = "Archive/Projects";
            string root = Path.Combine(_tempDirectory, "root");
            string target = Directory.CreateDirectory(Path.Combine(root, path)).FullName;
            RemoteDirectoryMaterializationRequest request = CreateDirectoryRequest(root, path);
            WindowsCloudFilesDirectoryPlaceholderIdentity previous = WindowsCloudFilesDirectoryPlaceholderIdentity
                .Create(request, previousPath) with { NodeId = Guid.NewGuid() };
            SqliteSyncStateStore store = new(Path.Combine(_tempDirectory, "state.db"));
            await store.InitializeAsync();
            SyncStateEntry targetState = new()
            {
                SyncPairId = request.SyncPairId,
                Kind = SyncEntryKind.Directory,
                RelativePath = path,
                RemoteNodeId = request.RemoteDirectory.Id,
            };
            switch (scenario)
            {
                case "still tracked":
                    await store.UpsertAsync(new SyncStateEntry
                    {
                        SyncPairId = request.SyncPairId, Kind = SyncEntryKind.Directory,
                        RelativePath = previousPath, RemoteNodeId = previous.NodeId,
                    });
                    break;
                case "unconfirmed target":
                    targetState.RemoteNodeId = Guid.NewGuid();
                    break;
                case "different target":
                    targetState.RelativePath = "Other";
                    break;
                case "other pair":
                    previous = previous with { SyncPairId = Guid.NewGuid() };
                    break;
                case "other root":
                    previous = previous with { RemoteRootNodeId = Guid.NewGuid() };
                    break;
                case "orphan":
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(scenario));
            }
            await store.UpsertAsync(targetState);
            FakeCloudFilesNativeApi native = new();
            byte[] original = previous.ToBytes();
            native.PlaceholderIdentities[target] = original;
            FileAttributes attributes = FileAttributes.Directory | FileAttributes.ReparsePoint;
            WindowsCloudFilesDiagnostics diagnostics = new();
            WindowsCloudFilesAdapter adapter = new(CreatePolicy(), native,
                diagnostics: diagnostics,
                isReparsePoint: candidate => candidate == target,
                isCloudFilesReparsePoint: candidate => candidate == target,
                readFileAttributes: _ => attributes);

            if (repair)
            {
                Assert.That(await adapter.FinalizeTrackedDirectoryAsync(request, store, CancellationToken.None), Is.True);
                Assert.That(native.InSyncPaths, Is.Empty);
                Assert.That(native.PinStates, Is.Empty);
                attributes |= (FileAttributes)0x00080000;
                Assert.That(await adapter.FinalizeTrackedDirectoryAsync(request, store, CancellationToken.None), Is.False);
                WindowsCloudFilesDirectoryPlaceholderIdentity updated =
                    WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(native.PlaceholderIdentities[target]);
                Assert.That(updated.NodeId, Is.EqualTo(request.RemoteDirectory.Id));
                Assert.That(updated.RelativePath, Is.EqualTo(path));
                Assert.That(native.IdentityUpdatedPaths, Is.EqualTo(new[] { target }));
            }
            else
            {
                InvalidOperationException? failure = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                    await adapter.FinalizeTrackedDirectoryAsync(request, store, CancellationToken.None));
                if (scenario is "still tracked" or "unconfirmed target" or "different target")
                {
                    Assert.That(failure!.Message, Is.EqualTo(VirtualFileUserFacingCopy.CreateFolderLocationUnconfirmedMessage(path)));
                    WindowsCloudFilesDiagnosticEvent diagnostic = diagnostics.Snapshot().Single(item =>
                        item.Operation == "replace-directory-identity" && item.Status == "blocked");
                    Assert.That(diagnostic.RelativePath, Is.EqualTo(path));
                    Assert.That(diagnostic.Details, Does.Contain(previousPath).And.Contain(previous.NodeId.ToString("D")));
                }
                Assert.That(native.IdentityUpdatedPaths, Is.Empty);
                Assert.That(native.PlaceholderIdentities[target], Is.EqualTo(original));
            }

            Assert.That(native.UpdatedPlaceholders, Is.Empty);
            Assert.That(native.PinStates, Is.Empty);
            Assert.That(native.InSyncPaths, Is.Empty);
        }
    }
}
