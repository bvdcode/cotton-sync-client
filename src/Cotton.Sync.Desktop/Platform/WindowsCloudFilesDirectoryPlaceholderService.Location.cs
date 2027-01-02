// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesDirectoryPlaceholderService
    {
        private static readonly EnumerationOptions DirectoryEnumerationOptions = new()
        {
            AttributesToSkip = 0,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
        };

        private async ValueTask<bool> HasLeftItsPlaceAsync(
            RemoteDirectoryMaterializationRequest request,
            ISyncStateStore stateStore,
            CancellationToken cancellationToken)
        {
            string path = SyncPath.Normalize(request.RelativePath);
            string fullPath = Path.GetFullPath(Path.Combine(request.LocalRootPath, path));
            if (!IsExistingDirectory(fullPath) || isReparsePoint(fullPath))
            {
                return false;
            }

            SyncStateEntry? entry = await stateStore.GetAsync(request.SyncPairId, path, cancellationToken)
                .ConfigureAwait(false);
            // After the clock moves back, a sync time in the future says nothing about which folder is newer.
            return entry is not null
                && (Directory.GetCreationTimeUtc(fullPath) > entry.SyncedAtUtc || entry.SyncedAtUtc > DateTime.UtcNow)
                && ExistsElsewhere(request, cancellationToken);
        }

        private bool ExistsElsewhere(RemoteDirectoryMaterializationRequest request, CancellationToken cancellationToken)
        {
            Stack<string> pending = new([Path.GetFullPath(request.LocalRootPath)]);
            while (pending.TryPop(out string? parent))
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (string directory in Directory.EnumerateDirectories(parent, "*", DirectoryEnumerationOptions))
                {
                    if (SyncPathIgnoreRules.ShouldIgnore(Path.GetRelativePath(request.LocalRootPath, directory)))
                    {
                        continue;
                    }

                    if (isCloudFilesReparsePoint(directory) && ReadNodeId(request, directory) == request.RemoteDirectory.Id)
                    {
                        return true;
                    }

                    pending.Push(directory);
                }
            }

            return false;
        }

        private Guid? ReadNodeId(RemoteDirectoryMaterializationRequest request, string fullPath)
        {
            try
            {
                return WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(nativeApi.GetPlaceholderIdentity(fullPath)).NodeId;
            }
            catch (WindowsCloudFilesNativeException exception) when (exception.IsMissingPath)
            {
                operationExecutor.RecordFailure("find-directory-identity", request.SyncPairId, request.LocalRootPath,
                    Path.GetRelativePath(request.LocalRootPath, fullPath), exception);
                return null;
            }
        }
    }
}
