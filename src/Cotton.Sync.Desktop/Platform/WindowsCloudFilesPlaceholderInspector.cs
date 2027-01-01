// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesPlaceholderInspector(
        IWindowsCloudFilesNativeApi nativeApi,
        WindowsCloudFilesRegistrationManager registrationManager,
        WindowsCloudFilesPathGuard pathGuard,
        WindowsCloudFilesInSyncManager inSyncManager,
        WindowsCloudFilesNativeOperationExecutor operationExecutor)
    {
        public WindowsCloudFilesPlaceholderReader CreateReader(SyncPairSettings syncPair)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            return new WindowsCloudFilesPlaceholderReader(
                registrationManager.CreateRegistration(syncPair),
                nativeApi,
                pathGuard,
                operationExecutor);
        }

        public void UpdateIdentity(
            SyncPairSettings syncPair,
            string relativePath,
            byte[] placeholderIdentity)
        {
            ArgumentNullException.ThrowIfNull(placeholderIdentity);
            string fullPlaceholderPath = CreateReader(syncPair).ResolvePath(relativePath);
            nativeApi.UpdatePlaceholderIdentity(fullPlaceholderPath, placeholderIdentity);
            inSyncManager.NotifyShellPathUpdated(fullPlaceholderPath, isDirectory: false);
        }
    }
}
