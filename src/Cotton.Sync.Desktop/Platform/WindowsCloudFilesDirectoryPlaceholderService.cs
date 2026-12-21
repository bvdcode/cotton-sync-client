// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using static Cotton.Sync.Desktop.Platform.WindowsCloudFilesPlaceholderFactory;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesDirectoryPlaceholderService(
        WindowsVirtualFilesRootSafetyPolicy rootSafety,
        IWindowsCloudFilesNativeApi nativeApi,
        IWindowsCloudFilesDiagnostics diagnostics,
        Func<string, bool> isReparsePoint,
        Func<string, bool> isCloudFilesReparsePoint,
        WindowsCloudFilesPinStateResolver pinStateResolver,
        WindowsCloudFilesRegistrationManager registrationManager,
        WindowsCloudFilesNativeOperationExecutor operationExecutor,
        WindowsCloudFilesPathGuard pathGuard,
        WindowsCloudFilesInSyncManager inSyncManager)
    {
        public void CreateDirectoryPlaceholder(RemoteDirectoryMaterializationRequest request)
        {
            EnsureDirectoryPlaceholder(request, createIfMissing: true);
        }

        private (bool Completed, byte[]? DisplacedIdentity, string? PendingPath) EnsureDirectoryPlaceholder(
            RemoteDirectoryMaterializationRequest request, bool createIfMissing)
        {
            ArgumentNullException.ThrowIfNull(request);
            WindowsVirtualFilesRootSafetyResult safety = rootSafety.Validate(request.LocalRootPath);
            if (!safety.IsSafe)
            {
                throw new InvalidOperationException(safety.Details);
            }

            Guid syncPairId = ParseSyncPairId(request.SyncPairId);
            string normalizedPath = SyncPath.Normalize(request.RelativePath);
            PlaceholderPath placeholderPath = ResolvePlaceholderPath(safety.FullPath, normalizedPath);
            pathGuard.EnsureNoForeignReparsePointDescendant(safety.FullPath, placeholderPath.BaseDirectoryPath);
            byte[] syncRootIdentity = CreateSyncRootIdentity(syncPairId, request.RemoteRootNodeId);
            byte[] directoryIdentity = CreateDirectoryIdentity(request, normalizedPath);

            string fullPlaceholderPath = Path.Combine(
                placeholderPath.BaseDirectoryPath,
                placeholderPath.RelativeFileName);
            bool directoryExists = IsExistingDirectory(fullPlaceholderPath);
            if (!directoryExists && !createIfMissing)
            {
                return (false, null, null);
            }

            registrationManager.EnsureRegistered(request.SyncPairId, safety.FullPath, syncRootIdentity);
            WindowsCloudFilesNativePlaceholder directoryPlaceholder = CreateDirectoryNativePlaceholder(
                placeholderPath, directoryIdentity, request.RemoteDirectory);
            if (directoryExists && isReparsePoint(fullPlaceholderPath))
            {
                return RepairDirectoryReparsePoint(request, syncPairId, normalizedPath,
                    fullPlaceholderPath, directoryPlaceholder, createIfMissing);
            }

            if (!directoryExists || (createIfMissing && TryDeleteEmptyDirectory(fullPlaceholderPath)))
            {
                CreateRemoteDirectoryPlaceholder(
                    request,
                    safety.FullPath,
                    normalizedPath,
                    fullPlaceholderPath,
                    directoryPlaceholder);
                return (true, null, null);
            }

            ConvertExistingDirectoryPlaceholder(
                request,
                safety.FullPath,
                normalizedPath,
                fullPlaceholderPath,
                directoryIdentity,
                directoryPlaceholder);
            return (true, null, null);
        }

        private (bool Completed, byte[]? DisplacedIdentity, string? PendingPath) RepairDirectoryReparsePoint(
            RemoteDirectoryMaterializationRequest request, Guid syncPairId,
            string normalizedPath, string fullPath, WindowsCloudFilesNativePlaceholder placeholder, bool createIfMissing)
        {
            if (!isCloudFilesReparsePoint(fullPath))
            {
                throw new InvalidOperationException("Virtual-files directory placeholder path cannot replace a non-Cloud Files reparse point.");
            }

            try
            {
                byte[]? displacedIdentity = GetDisplacedDirectoryIdentity(request, syncPairId, fullPath, createIfMissing);
                if (displacedIdentity is not null)
                {
                    return (false, displacedIdentity, null);
                }

                WindowsCloudFilesPlaceholderState state = nativeApi.GetPlaceholderState(fullPath);
                if (state == WindowsCloudFilesPlaceholderState.Invalid || !state.HasFlag(WindowsCloudFilesPlaceholderState.InSync))
                {
                    if (createIfMissing || !state.HasFlag(WindowsCloudFilesPlaceholderState.Placeholder)
                        || state.HasFlag(WindowsCloudFilesPlaceholderState.Partial)
                        || pinStateResolver.ReadExisting(fullPath) == WindowsCloudFilesPinState.Pinned)
                    {
                        RecordPendingDirectory(request);
                        return (false, null, null);
                    }
                    return (false, null, fullPath);
                }

                RepairExistingDirectoryPlaceholder(request, request.LocalRootPath, normalizedPath, fullPath, placeholder);
                return (true, null, null);
            }
            catch (Exception exception)
            {
                operationExecutor.RecordFailure("convert-directory-placeholder", request.SyncPairId,
                    request.LocalRootPath, normalizedPath, exception);
                throw;
            }
        }

        private byte[]? GetDisplacedDirectoryIdentity(RemoteDirectoryMaterializationRequest request,
            Guid syncPairId, string fullPlaceholderPath, bool createIfMissing)
        {
            byte[] bytes = nativeApi.GetPlaceholderIdentity(fullPlaceholderPath);
            WindowsCloudFilesDirectoryPlaceholderIdentity identity = WindowsCloudFilesDirectoryPlaceholderIdentity.Parse(bytes);
            if (identity.SyncPairId == syncPairId && identity.RemoteRootNodeId == request.RemoteRootNodeId)
            {
                if (identity.NodeId == request.RemoteDirectory.Id)
                {
                    return null;
                }

                if (!createIfMissing && identity.NodeId != Guid.Empty && request.RemoteDirectory.Id != Guid.Empty)
                {
                    return bytes;
                }
            }

            diagnostics.Record("validate-directory-identity", "mismatch", request.SyncPairId,
                request.LocalRootPath, request.RelativePath,
                $"Expected pair={syncPairId:D}, root={request.RemoteRootNodeId:D}, node={request.RemoteDirectory.Id:D}; "
                + $"found pair={identity.SyncPairId:D}, root={identity.RemoteRootNodeId:D}, node={identity.NodeId:D}, path={identity.RelativePath}.");
            throw new InvalidOperationException(
                $"{request.RelativePath}: Existing Cloud Files directory placeholder has a foreign or stale identity.");
        }

        private void CreateRemoteDirectoryPlaceholder(
            RemoteDirectoryMaterializationRequest request,
            string localRootPath,
            string normalizedPath,
            string fullPlaceholderPath,
            WindowsCloudFilesNativePlaceholder directoryPlaceholder)
        {
            const string operation = "create-directory-placeholder";
            ApplyDirectoryPlaceholderOperation(
                request,
                localRootPath,
                normalizedPath,
                fullPlaceholderPath,
                directoryPlaceholder.BaseDirectoryPath,
                operation,
                () => operationExecutor.ExecuteWithTransientPathRetry(
                    () => nativeApi.CreatePlaceholder(directoryPlaceholder),
                    operation,
                    request.SyncPairId,
                    localRootPath,
                    normalizedPath),
                "Windows Cloud Files directory placeholder was created and marked in sync.");
        }

        private void ConvertExistingDirectoryPlaceholder(
            RemoteDirectoryMaterializationRequest request,
            string localRootPath,
            string normalizedPath,
            string fullPlaceholderPath,
            byte[] directoryIdentity,
            WindowsCloudFilesNativePlaceholder directoryPlaceholder)
        {
            const string operation = "convert-directory-placeholder";
            ApplyDirectoryPlaceholderOperation(
                request,
                localRootPath,
                normalizedPath,
                fullPlaceholderPath,
                directoryPlaceholder.BaseDirectoryPath,
                operation,
                () =>
                {
                    operationExecutor.ExecuteWithTransientPathRetry(
                        () => nativeApi.ConvertToPlaceholder(
                            fullPlaceholderPath,
                            directoryIdentity,
                            isDirectory: true,
                            markInSync: true),
                        operation,
                        request.SyncPairId,
                        localRootPath,
                        normalizedPath);
                    operationExecutor.ExecuteWithTransientPathRetry(
                        () => nativeApi.UpdatePlaceholder(directoryPlaceholder),
                        "update-directory-placeholder",
                        request.SyncPairId,
                        localRootPath,
                        normalizedPath);
                },
                "Windows Cloud Files directory placeholder was converted and marked in sync.");
        }

        private void ApplyDirectoryPlaceholderOperation(
            RemoteDirectoryMaterializationRequest request,
            string localRootPath,
            string normalizedPath,
            string fullPlaceholderPath,
            string baseDirectoryPath,
            string operation,
            Action placeholderOperation,
            string completedDetails)
        {
            try
            {
                WindowsCloudFilesPinState pinState = pinStateResolver.ResolveNew(baseDirectoryPath);
                placeholderOperation();
                operationExecutor.ExecuteWithTransientPathRetry(
                    () => nativeApi.SetPinState(fullPlaceholderPath, pinState),
                    "set-pin-state",
                    request.SyncPairId,
                    localRootPath,
                    normalizedPath);
                operationExecutor.ExecuteWithTransientPathRetry(
                    () => inSyncManager.SetAndVerifyInSyncState(fullPlaceholderPath),
                    "set-in-sync-state",
                    request.SyncPairId,
                    localRootPath,
                    normalizedPath);
                inSyncManager.NotifyShellPathUpdated(fullPlaceholderPath, isDirectory: true);
            }
            catch (Exception exception)
            {
                operationExecutor.RecordFailure(
                    operation,
                    request.SyncPairId,
                    localRootPath,
                    normalizedPath,
                    exception);
                throw;
            }

            diagnostics.Record(
                operation,
                "completed",
                request.SyncPairId,
                localRootPath,
                normalizedPath,
                completedDetails);
        }

        private static bool IsExistingDirectory(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.Directory) != 0;
            }
            catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
        }

        private static bool TryDeleteEmptyDirectory(string directoryPath)
        {
            try
            {
                using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(directoryPath).GetEnumerator();
                if (entries.MoveNext())
                {
                    return false;
                }

                Directory.Delete(directoryPath);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private void RepairExistingDirectoryPlaceholder(
            RemoteDirectoryMaterializationRequest request,
            string localRootPath,
            string normalizedPath,
            string fullPlaceholderPath,
            WindowsCloudFilesNativePlaceholder directoryPlaceholder)
        {
            WindowsCloudFilesPinState? existingPinState = pinStateResolver.ReadExisting(fullPlaceholderPath);
            operationExecutor.ExecuteWithTransientPathRetry(
                () => nativeApi.UpdatePlaceholder(directoryPlaceholder),
                "update-directory-placeholder",
                request.SyncPairId,
                localRootPath,
                normalizedPath);
            if (existingPinState.HasValue)
            {
                operationExecutor.ExecuteWithTransientPathRetry(
                    () => nativeApi.SetPinState(fullPlaceholderPath, existingPinState.Value),
                    "set-pin-state",
                    request.SyncPairId,
                    localRootPath,
                    normalizedPath);
            }
            operationExecutor.ExecuteWithTransientPathRetry(
                () => inSyncManager.SetAndVerifyInSyncState(fullPlaceholderPath),
                "set-in-sync-state",
                request.SyncPairId,
                localRootPath,
                normalizedPath);
            inSyncManager.NotifyShellPathUpdated(fullPlaceholderPath, isDirectory: true);
            diagnostics.Record(
                "convert-directory-placeholder",
                "repaired-placeholder",
                request.SyncPairId,
                localRootPath,
                normalizedPath,
                "Windows Cloud Files directory placeholder already existed and was repaired.");
        }
    }
}
