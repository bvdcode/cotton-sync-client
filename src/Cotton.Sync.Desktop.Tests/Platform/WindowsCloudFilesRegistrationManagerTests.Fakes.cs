using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesRegistrationManagerTests
    {
        private class FakeStorageProviderRegistrar(List<string> operations)
            : IWindowsStorageProviderSyncRootRegistrar
        {
            public List<WindowsStorageProviderSyncRootRegistration> Registrations { get; } = [];

            public Exception? UnregisterException { get; init; }

            public bool IsSupported()
            {
                return true;
            }

            public bool IsRegistered(Guid syncPairId)
            {
                return Registrations.Any(item => item.SyncPairId == syncPairId);
            }

            public string? GetRegisteredLocalRootPath(Guid syncPairId)
            {
                return Registrations.FirstOrDefault(item => item.SyncPairId == syncPairId)?.LocalRootPath;
            }

            public void Register(WindowsStorageProviderSyncRootRegistration registration)
            {
                operations.Add("storage-register");
                Registrations.RemoveAll(item => item.SyncPairId == registration.SyncPairId);
                Registrations.Add(registration);
            }

            public void Unregister(Guid syncPairId, string? localRootPath)
            {
                operations.Add("storage-unregister");
                if (UnregisterException is not null)
                {
                    throw UnregisterException;
                }

                Registrations.RemoveAll(item => item.SyncPairId == syncPairId);
            }

            public void UnregisterAllForCurrentUser()
            {
            }
        }

        private class FakeNativeApi(List<string> operations) : IWindowsCloudFilesNativeApi
        {
            public Exception? RegisterException { get; init; }

            public Exception? UnregisterException { get; init; }

            public Exception? ConnectException { get; init; }

            public void RegisterSyncRoot(WindowsCloudFilesNativeSyncRootRegistration registration)
            {
                operations.Add("native-register");
                if (RegisterException is not null)
                {
                    throw RegisterException;
                }
            }

            public void UnregisterSyncRoot(string localRootPath)
            {
                operations.Add("native-unregister");
                if (UnregisterException is not null)
                {
                    throw UnregisterException;
                }
            }

            public void CreatePlaceholder(WindowsCloudFilesNativePlaceholder placeholder)
            {
            }

            public void UpdatePlaceholder(WindowsCloudFilesNativePlaceholder placeholder)
            {
            }

            public void SetPinState(string filePath, WindowsCloudFilesPinState pinState)
            {
            }

            public void SetInSyncState(string filePath, bool inSync = true)
            {
            }

            public WindowsCloudFilesPlaceholderState GetPlaceholderState(string filePath)
            {
                return WindowsCloudFilesPlaceholderState.Invalid;
            }

            public void HydratePlaceholder(string filePath)
            {
            }

            public WindowsCloudFilesConnection ConnectSyncRoot(WindowsCloudFilesConnectionRequest request)
            {
                operations.Add("native-connect");
                if (ConnectException is not null)
                {
                    throw ConnectException;
                }

                return new WindowsCloudFilesConnection(
                    request.LocalRootPath,
                    new WindowsCloudFilesConnectionKey(1),
                    DisconnectSyncRoot);
            }

            public void DisconnectSyncRoot(WindowsCloudFilesConnectionKey connectionKey)
            {
            }

            public void TransferData(WindowsCloudFilesTransferData transfer)
            {
            }

            public void ReportProviderProgress(WindowsCloudFilesProviderProgress progress)
            {
            }

            public void AcknowledgeDehydrate(WindowsCloudFilesAckDehydrateData dehydrate)
            {
            }

            public void DehydratePlaceholder(string filePath)
            {
            }
        }

        private class NoOpCallbackHandler : IWindowsCloudFilesCallbackHandler
        {
            public Task HandleFetchDataAsync(
                WindowsCloudFilesFetchDataRequest request,
                CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public void CancelFetchData(WindowsCloudFilesCancelFetchDataRequest request)
            {
            }

            public Task HandleDehydrateAsync(
                WindowsCloudFilesDehydrateRequest request,
                CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public void NotifyDehydrateCompleted(WindowsCloudFilesDehydrateCompletionNotification notification)
            {
            }
        }
    }
}
