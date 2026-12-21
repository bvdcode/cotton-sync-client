// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Text.Json;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesDirectoryPlaceholderService
    {
        private async ValueTask<bool> CompletePendingDirectoryAsync(RemoteDirectoryMaterializationRequest request,
            ISyncStateStore stateStore, string fullPath, CancellationToken cancellationToken)
        {
            Dictionary<string, (SyncEntryKind Kind, Guid? RemoteId)> children = new(StringComparer.OrdinalIgnoreCase);
            await foreach ((string path, SyncEntryKind kind, Guid? remoteId) in stateStore
                .LoadDirectChildIdentitiesAsync(request.SyncPairId, request.RelativePath, cancellationToken).ConfigureAwait(false))
            {
                if (!SyncPathIgnoreRules.ShouldIgnore(path))
                {
                    children.Add(path, (kind, remoteId));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!CanCompleteDirectory(request, fullPath, children, cancellationToken))
                {
                    RecordPendingDirectory(request);
                    return false;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or WindowsCloudFilesNativeException or JsonException or InvalidOperationException)
            {
                RecordPendingDirectory(request, exception);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                inSyncManager.SetAndVerifyInSyncState(fullPath);
            }
            catch (Exception exception) when (WindowsCloudFilesNativeException.IndicatesMissingPath(exception))
            {
                RecordPendingDirectory(request, exception);
                return false;
            }
            inSyncManager.NotifyShellPathUpdated(fullPath, isDirectory: true);
            diagnostics.Record("convert-directory-placeholder", "completed", request.SyncPairId,
                request.LocalRootPath, request.RelativePath, "Confirmed all direct children and marked the directory in sync.");
            return true;
        }

        private bool CanCompleteDirectory(RemoteDirectoryMaterializationRequest request, string fullPath,
            Dictionary<string, (SyncEntryKind Kind, Guid? RemoteId)> children, CancellationToken cancellationToken)
        {
            string path = SyncPath.Normalize(request.RelativePath);
            WindowsCloudFilesDirectoryPlaceholderIdentity expected = WindowsCloudFilesDirectoryPlaceholderIdentity.Create(request, path);
            pathGuard.EnsureNoForeignReparsePointDescendant(request.LocalRootPath, fullPath);
            if (!IsMatchingPendingDirectory(fullPath, expected))
            {
                return false;
            }

            foreach (FileSystemInfo child in new DirectoryInfo(fullPath).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string childPath = path + "/" + child.Name;
                if (SyncPathIgnoreRules.ShouldIgnore(childPath))
                {
                    continue;
                }

                if (!children.Remove(childPath, out (SyncEntryKind Kind, Guid? RemoteId) tracked)
                    || tracked.RemoteId is not Guid id || id == Guid.Empty
                    || !IsSyncedChild(child, tracked.Kind, id, childPath, expected))
                {
                    return false;
                }
            }

            return children.Count == 0 && IsMatchingPendingDirectory(fullPath, expected);
        }

        private bool IsMatchingPendingDirectory(string fullPath, WindowsCloudFilesDirectoryPlaceholderIdentity expected)
        {
            if (!isCloudFilesReparsePoint(fullPath) || pinStateResolver.IsPinned(fullPath))
            {
                return false;
            }
            WindowsCloudFilesPlaceholderState state = nativeApi.GetPlaceholderState(fullPath);
            if (!state.HasFlag(WindowsCloudFilesPlaceholderState.Placeholder)
                || state.HasFlag(WindowsCloudFilesPlaceholderState.Partial)
                || state.HasFlag(WindowsCloudFilesPlaceholderState.InSync))
            {
                return false;
            }

            WindowsCloudFilesDirectoryPlaceholderIdentity identity =
                WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(nativeApi.GetPlaceholderIdentity(fullPath));
            return identity.SyncPairId == expected.SyncPairId && identity.RemoteRootNodeId == expected.RemoteRootNodeId
                && identity.NodeId == expected.NodeId && identity.NodeId != Guid.Empty
                && string.Equals(identity.RelativePath, expected.RelativePath, StringComparison.OrdinalIgnoreCase);
        }

        private bool IsSyncedChild(FileSystemInfo child, SyncEntryKind kind, Guid remoteId, string childPath,
            WindowsCloudFilesDirectoryPlaceholderIdentity parent)
        {
            if (!isCloudFilesReparsePoint(child.FullName))
            {
                return false;
            }

            WindowsCloudFilesPlaceholderState state = nativeApi.GetPlaceholderState(child.FullName);
            if (state == WindowsCloudFilesPlaceholderState.Invalid || !state.HasFlag(WindowsCloudFilesPlaceholderState.Placeholder)
                || !state.HasFlag(WindowsCloudFilesPlaceholderState.InSync))
            {
                return false;
            }

            byte[] bytes = nativeApi.GetPlaceholderIdentity(child.FullName);
            switch (kind)
            {
                case SyncEntryKind.Directory when child is DirectoryInfo:
                    WindowsCloudFilesDirectoryPlaceholderIdentity directory = WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(bytes);
                    return !state.HasFlag(WindowsCloudFilesPlaceholderState.Partial) && directory.NodeId == remoteId
                        && MatchesChild(parent, childPath, directory.SyncPairId, directory.RemoteRootNodeId, directory.RelativePath);
                case SyncEntryKind.File when child is FileInfo:
                    WindowsCloudFilesPlaceholderIdentity file = WindowsCloudFilesPlaceholderIdentity.Parse(bytes);
                    return !pinStateResolver.IsAwaitingHydration(child.FullName, state) && file.NodeFileId == remoteId
                        && MatchesChild(parent, childPath, file.SyncPairId, file.RemoteRootNodeId, file.RelativePath);
                default:
                    return false;
            }
        }

        private static bool MatchesChild(WindowsCloudFilesDirectoryPlaceholderIdentity parent, string childPath,
            Guid pairId, Guid rootId, string identityPath)
        {
            return pairId == parent.SyncPairId && rootId == parent.RemoteRootNodeId
                && string.Equals(identityPath, childPath, StringComparison.OrdinalIgnoreCase);
        }

        private void RecordPendingDirectory(RemoteDirectoryMaterializationRequest request, Exception? exception = null)
        {
            diagnostics.Record("convert-directory-placeholder", "skipped-pending", request.SyncPairId,
                request.LocalRootPath, request.RelativePath,
                exception?.Message ?? "Directory availability or child synchronization is pending.", exception?.HResult);
        }
    }
}
