// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;
using Microsoft.Extensions.Logging;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class DesktopCloudFilesPlaceholderWriter
    {
        public Guid? ReadFileId(SyncPair syncPair, string relativePath)
        {
            if (!TryCreateSyncPairSettings(syncPair.SyncPairId, syncPair.LocalRootPath,
                syncPair.RemoteRootNodeId, out SyncPairSettings settings))
            {
                return null;
            }

            try
            {
                byte[] bytes = _cloudFilesAdapter.GetPlaceholderIdentity(settings, relativePath);
                WindowsCloudFilesPlaceholderIdentity identity = WindowsCloudFilesPlaceholderIdentity.Parse(bytes);
                if (identity.SyncPairId != settings.Id || identity.RemoteRootNodeId != settings.RemoteRootNodeId)
                {
                    return null;
                }

                return identity.NodeFileId;
            }
            catch (Exception exception) when (IsRecoverablePlaceholderFailure(exception)
                || exception is System.Text.Json.JsonException)
            {
                _logger.LogWarning(exception, "Could not verify the Cloud Files identity of {RelativePath}.", relativePath);
                return null;
            }
        }

        public Guid? ReadDirectoryId(SyncPair syncPair, string relativePath)
        {
            if (!TryCreateSyncPairSettings(syncPair.SyncPairId, syncPair.LocalRootPath,
                syncPair.RemoteRootNodeId, out SyncPairSettings settings))
            {
                return null;
            }

            try
            {
                byte[] bytes = _cloudFilesAdapter.GetPlaceholderIdentity(settings, relativePath);
                WindowsCloudFilesDirectoryPlaceholderIdentity identity = WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(bytes);
                return identity.SyncPairId == settings.Id && identity.RemoteRootNodeId == settings.RemoteRootNodeId
                    ? identity.NodeId : null;
            }
            catch (Exception exception) when (IsRecoverablePlaceholderFailure(exception)
                || exception is System.Text.Json.JsonException)
            {
                _logger.LogWarning(exception, "Could not verify the Cloud Files directory identity of {RelativePath}.", relativePath);
                return null;
            }
        }

        private bool TryCreateSyncPairSettings(
            string pairId, string localRootPath, Guid remoteRootNodeId,
            out SyncPairSettings syncPair)
        {
            if (!Guid.TryParse(pairId, out Guid syncPairId))
            {
                _logger.LogDebug(
                    "Skipping Cloud Files operation because sync pair id is not a GUID.");
                syncPair = null!;
                return false;
            }

            syncPair = new SyncPairSettings
            {
                Id = syncPairId,
                DisplayName = "Cotton Sync",
                LocalRootPath = localRootPath,
                RemoteDisplayPath = "/",
                RemoteRootNodeId = remoteRootNodeId,
                Mode = SyncPairMode.WindowsVirtualFiles,
                IsEnabled = true,
            };
            return true;
        }
    }
}
