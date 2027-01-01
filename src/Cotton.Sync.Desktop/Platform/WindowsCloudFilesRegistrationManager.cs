// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesRegistrationManager(
        WindowsVirtualFilesRootSafetyPolicy rootSafety,
        IWindowsCloudFilesNativeApi nativeApi,
        IWindowsStorageProviderSyncRootRegistrar? storageProviderRegistrar,
        IWindowsCloudFilesDiagnostics diagnostics)
    {
        private const int HResultCloudFileInvalidOperation = unchecked((int)0x8007017C);
        private readonly object _registrationGate = new();
        private readonly HashSet<string> _registeredRootPaths = new(StringComparer.OrdinalIgnoreCase);

        public WindowsCloudFilesSyncRootRegistration CreateRegistration(SyncPairSettings syncPair)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles)
            {
                throw new InvalidOperationException(
                    "Cloud Files registration requires a Windows virtual-files sync pair.");
            }

            WindowsVirtualFilesRootSafetyResult safety = rootSafety.Validate(syncPair.LocalRootPath);
            if (!safety.IsSafe)
            {
                throw new InvalidOperationException(safety.Details);
            }

            return new WindowsCloudFilesSyncRootRegistration(
                syncPair.Id,
                WindowsCloudFilesProviderMetadata.ProviderId,
                string.IsNullOrWhiteSpace(syncPair.DisplayName) ? "Cotton Sync" : syncPair.DisplayName.Trim(),
                safety.FullPath);
        }

        public bool EnsureRegistered(string syncPairId, string localRootPath, byte[] syncRootIdentity)
        {
            lock (_registrationGate)
            {
                if (_registeredRootPaths.Contains(localRootPath))
                {
                    return false;
                }

                ThrowIfRootMissing(localRootPath);

                bool storageProviderRegistered = false;
                string? existingStorageProviderRootPath = null;
                Guid parsedSyncPairId = Guid.Empty;
                try
                {
                    parsedSyncPairId = Guid.Parse(syncPairId);
                    existingStorageProviderRootPath = storageProviderRegistrar?.GetRegisteredLocalRootPath(parsedSyncPairId);
                    storageProviderRegistered = storageProviderRegistrar is not null;
                    storageProviderRegistrar?.Register(CreateStorageProviderRegistration(parsedSyncPairId, localRootPath));
                    nativeApi.RegisterSyncRoot(new WindowsCloudFilesNativeSyncRootRegistration(
                        localRootPath,
                        WindowsCloudFilesProviderMetadata.ProviderName,
                        WindowsCloudFilesProviderMetadata.ResolveVersion(),
                        WindowsCloudFilesProviderMetadata.ProviderGuid,
                        syncRootIdentity));
                    _registeredRootPaths.Add(localRootPath);
                    return true;
                }
                catch (Exception exception)
                {
                    if (storageProviderRegistered && existingStorageProviderRootPath is null)
                    {
                        TryRollbackStorageProviderRegistration(parsedSyncPairId, localRootPath);
                    }
                    else if (storageProviderRegistered
                        && existingStorageProviderRootPath is not null
                        && !AreSameLocalRootPath(existingStorageProviderRootPath, localRootPath))
                    {
                        TryRestoreStorageProviderRegistration(parsedSyncPairId, existingStorageProviderRootPath);
                    }

                    RecordFailure("register-sync-root", syncPairId, localRootPath, exception);
                    throw;
                }
            }
        }

        private static WindowsStorageProviderSyncRootRegistration CreateStorageProviderRegistration(
            Guid syncPairId,
            string localRootPath)
        {
            return new WindowsStorageProviderSyncRootRegistration(
                syncPairId,
                localRootPath,
                WindowsCloudFilesProviderMetadata.ResolveVersion(),
                WindowsStorageProviderSyncRootRegistrar.ResolveDefaultIconResource());
        }

        private void TryRollbackStorageProviderRegistration(Guid syncPairId, string localRootPath)
        {
            try
            {
                storageProviderRegistrar!.Unregister(syncPairId, localRootPath);
            }
            catch (Exception exception)
            {
                diagnostics.Record(
                    "rollback-storage-provider-sync-root",
                    "failed",
                    syncPairId.ToString(),
                    localRootPath,
                    null,
                    exception.Message,
                    exception is WindowsCloudFilesNativeException nativeException ? nativeException.HResult : null);
            }
        }

        private void TryRestoreStorageProviderRegistration(Guid syncPairId, string localRootPath)
        {
            try
            {
                storageProviderRegistrar!.Unregister(syncPairId, localRootPath: null);
                RegisterStorageProviderRoot(syncPairId, localRootPath);
            }
            catch (Exception exception)
            {
                diagnostics.Record(
                    "restore-storage-provider-sync-root",
                    "failed",
                    syncPairId.ToString(),
                    localRootPath,
                    null,
                    exception.Message,
                    exception is WindowsCloudFilesNativeException nativeException ? nativeException.HResult : null);
            }
        }

        private void RegisterStorageProviderRoot(Guid syncPairId, string localRootPath)
        {
            storageProviderRegistrar!.Register(CreateStorageProviderRegistration(syncPairId, localRootPath));
        }

        public bool IsRegistered(SyncPairSettings syncPair)
        {
            return nativeApi.IsSyncRootRegistered(CreateRegistration(syncPair).LocalRootPath);
        }

        public void Unregister(SyncPairSettings syncPair)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            WindowsCloudFilesSyncRootRegistration registration = CreateRegistration(syncPair);
            Exception? failure = null;
            ForgetRegisteredRoot(registration.LocalRootPath);
            try
            {
                nativeApi.UnregisterSyncRoot(registration.LocalRootPath);
            }
            catch (WindowsCloudFilesNativeException exception) when (IsMissingSyncRoot(exception))
            {
                diagnostics.Record(
                    "unregister-sync-root",
                    "skipped",
                    syncPair.Id.ToString(),
                    registration.LocalRootPath,
                    null,
                    "Windows Cloud Files sync root was already absent.",
                    exception.HResult);
            }
            catch (Exception exception)
            {
                failure = exception;
                RecordFailure("unregister-sync-root", syncPair.Id.ToString(), registration.LocalRootPath, exception);
            }

            try
            {
                storageProviderRegistrar?.Unregister(syncPair.Id, registration.LocalRootPath);
                if (CanConfirmRecoveredUnregisterFailure(failure, syncPair.Id))
                {
                    diagnostics.Record(
                        "unregister-sync-root",
                        "recovered",
                        syncPair.Id.ToString(),
                        registration.LocalRootPath,
                        null,
                        "Windows StorageProvider unregister confirmed that the sync root is absent after the native unregister returned an invalid-operation state.",
                        HResultCloudFileInvalidOperation);
                    failure = null;
                }
            }
            catch (Exception exception)
            {
                failure ??= exception;
                RecordFailure(
                    "unregister-storage-provider-sync-root",
                    syncPair.Id.ToString(),
                    registration.LocalRootPath,
                    exception);
            }

            if (failure is not null)
            {
                throw failure;
            }

            diagnostics.Record(
                "unregister-sync-root",
                "completed",
                syncPair.Id.ToString(),
                registration.LocalRootPath,
                null,
                "Windows Cloud Files sync root was unregistered.");
        }

        private static void ThrowIfRootMissing(string localRootPath)
        {
            if (!Directory.Exists(localRootPath))
            {
                throw new DirectoryNotFoundException($"Local sync root was not found: {localRootPath}");
            }
        }

        private void ForgetRegisteredRoot(string localRootPath)
        {
            lock (_registrationGate)
            {
                _registeredRootPaths.Remove(localRootPath);
            }
        }

        private bool CanConfirmRecoveredUnregisterFailure(Exception? failure, Guid syncPairId)
        {
            return storageProviderRegistrar is not null
                && failure is WindowsCloudFilesNativeException
                {
                    Operation: "CfUnregisterSyncRoot",
                    HResult: HResultCloudFileInvalidOperation,
                }
                && !storageProviderRegistrar.IsRegistered(syncPairId);
        }

        public WindowsCloudFilesConnection Connect(
            SyncPairSettings syncPair,
            IWindowsCloudFilesCallbackHandler callbackHandler)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            ArgumentNullException.ThrowIfNull(callbackHandler);
            try
            {
                WindowsCloudFilesSyncRootRegistration registration = CreateRegistration(syncPair);
                ThrowIfRootMissing(registration.LocalRootPath);
                string? existingStorageProviderRootPath = storageProviderRegistrar?.GetRegisteredLocalRootPath(syncPair.Id);
                bool registeredForConnection = EnsureRegistered(
                    syncPair.Id.ToString(),
                    registration.LocalRootPath,
                    WindowsCloudFilesPlaceholderFactory.CreateSyncRootIdentity(
                        syncPair.Id,
                        syncPair.RemoteRootNodeId));
                try
                {
                    return nativeApi.ConnectSyncRoot(new WindowsCloudFilesConnectionRequest(
                        registration.LocalRootPath,
                        callbackHandler));
                }
                catch
                {
                    ForgetRegisteredRoot(registration.LocalRootPath);
                    if (registeredForConnection
                        && (existingStorageProviderRootPath is null
                            || !AreSameLocalRootPath(existingStorageProviderRootPath, registration.LocalRootPath)))
                    {
                        TryRollbackRegistration(syncPair, existingStorageProviderRootPath);
                    }

                    throw;
                }
            }
            catch (Exception exception)
            {
                RecordFailure("connect-sync-root", syncPair.Id.ToString(), syncPair.LocalRootPath, exception);
                throw;
            }
        }

        private void TryRollbackRegistration(
            SyncPairSettings syncPair,
            string? existingStorageProviderRootPath)
        {
            bool unregisterSucceeded = false;
            try
            {
                Unregister(syncPair);
                unregisterSucceeded = true;
            }
            catch (Exception exception)
            {
                diagnostics.Record(
                    "rollback-sync-root-registration",
                    "failed",
                    syncPair.Id.ToString(),
                    syncPair.LocalRootPath,
                    null,
                    exception.Message,
                    exception is WindowsCloudFilesNativeException nativeException ? nativeException.HResult : null);
            }

            if (existingStorageProviderRootPath is not null)
            {
                if (unregisterSucceeded)
                {
                    try
                    {
                        RegisterStorageProviderRoot(syncPair.Id, existingStorageProviderRootPath);
                    }
                    catch (Exception exception)
                    {
                        diagnostics.Record(
                            "restore-storage-provider-sync-root",
                            "failed",
                            syncPair.Id.ToString(),
                            existingStorageProviderRootPath,
                            null,
                            exception.Message,
                            exception is WindowsCloudFilesNativeException nativeException ? nativeException.HResult : null);
                    }
                }
                else
                {
                    TryRestoreStorageProviderRegistration(syncPair.Id, existingStorageProviderRootPath);
                }
            }
        }

        private static bool AreSameLocalRootPath(string leftPath, string rightPath)
        {
            return string.Equals(
                Path.GetFullPath(leftPath),
                Path.GetFullPath(rightPath),
                StringComparison.OrdinalIgnoreCase);
        }

        private void RecordFailure(
            string operation,
            string? syncPairId,
            string? localRootPath,
            Exception exception)
        {
            diagnostics.Record(
                operation,
                "failed",
                syncPairId,
                localRootPath,
                null,
                exception.Message,
                exception is WindowsCloudFilesNativeException nativeException ? nativeException.HResult : null);
        }

        private static bool IsMissingSyncRoot(WindowsCloudFilesNativeException exception)
        {
            return exception.Operation == "CfUnregisterSyncRoot"
                && (exception.IsMissingPath || exception.HResult == WindowsCloudFilesNativeException.HResultNotUnderSyncRoot);
        }
    }
}
