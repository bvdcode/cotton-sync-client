// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesDirectoryPlaceholderService
    {
        public async ValueTask<bool> FinalizeTrackedDirectoryAsync(RemoteDirectoryMaterializationRequest request,
            ISyncStateStore stateStore, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await HasLeftItsPlaceAsync(request, stateStore, cancellationToken).ConfigureAwait(false))
            {
                RecordPendingDirectory(request);
                return false;
            }

            (bool completed, byte[]? displacedIdentity, string? pendingPath) = EnsureDirectoryPlaceholder(request, createIfMissing: false);
            if (pendingPath is not null)
            {
                return await CompletePendingDirectoryAsync(request, stateStore, pendingPath, cancellationToken).ConfigureAwait(false);
            }

            if (displacedIdentity is null)
            {
                return completed;
            }

            WindowsCloudFilesDirectoryPlaceholderIdentity previous = WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(displacedIdentity);
            Guid currentNode = request.RemoteDirectory.Id;
            string path = SyncPath.Normalize(request.RelativePath);
            bool confirmed = false;
            await foreach (SyncStateEntry entry in stateStore.LoadEntriesByRemoteIdsAsync(
                request.SyncPairId, [previous.NodeId, currentNode], [], cancellationToken).ConfigureAwait(false))
            {
                if (entry.RemoteNodeId != currentNode || !string.Equals(path, entry.RelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    throw UnconfirmedLocation(request, path, previous, entry);
                }

                confirmed = true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!confirmed)
            {
                throw UnconfirmedLocation(request, path, previous, null);
            }

            string fullPath = Path.GetFullPath(Path.Combine(request.LocalRootPath, path));
            pathGuard.EnsureNoForeignReparsePointDescendant(request.LocalRootPath, Path.GetDirectoryName(fullPath)!);
            byte[] currentIdentity = WindowsCloudFilesDirectoryPlaceholderIdentity.Create(request, path).ToBytes();
            if (!nativeApi.ReplaceDirectoryIdentity(fullPath, displacedIdentity, currentIdentity))
            {
                return false;
            }

            diagnostics.Record("replace-directory-identity", "completed", request.SyncPairId, request.LocalRootPath, path,
                $"Previous node={previous.NodeId:D}, path={previous.RelativePath}; tracked node={currentNode:D}.");
            inSyncManager.NotifyShellPathUpdated(fullPath, isDirectory: true);
            return true;
        }

        private InvalidOperationException UnconfirmedLocation(RemoteDirectoryMaterializationRequest request,
            string path, WindowsCloudFilesDirectoryPlaceholderIdentity previous, SyncStateEntry? conflictingEntry)
        {
            diagnostics.Record("replace-directory-identity", "blocked", request.SyncPairId, request.LocalRootPath, path,
                $"Previous node={previous.NodeId:D}, path={previous.RelativePath}; expected node={request.RemoteDirectory.Id:D}; "
                + $"conflicting node={conflictingEntry?.RemoteNodeId:D}, path={conflictingEntry?.RelativePath}.");
            return new InvalidOperationException(VirtualFileUserFacingCopy.CreateFolderLocationUnconfirmedMessage(path));
        }
    }
}
