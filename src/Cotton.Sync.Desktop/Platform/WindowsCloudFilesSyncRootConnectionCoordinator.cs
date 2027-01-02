// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncApplication;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesSyncRootConnectionCoordinator(
        ISyncPairSettingsStore syncPairs,
        IWindowsCloudFilesAdapter cloudFiles,
        IWindowsCloudFilesCallbackHandler callbackHandler,
        ISyncStateStore stateStore,
        ILogger<WindowsCloudFilesSyncRootConnectionCoordinator>? logger = null) : ISyncCoreLifecycleComponent
    {
        public string Name => "Windows Cloud Files connection coordinator";

        private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
        private readonly IWindowsCloudFilesAdapter _cloudFiles = cloudFiles ?? throw new ArgumentNullException(nameof(cloudFiles));
        private readonly IWindowsCloudFilesCallbackHandler _callbackHandler = callbackHandler ?? throw new ArgumentNullException(nameof(callbackHandler));
        private readonly ILogger<WindowsCloudFilesSyncRootConnectionCoordinator> _logger = logger ?? NullLogger<WindowsCloudFilesSyncRootConnectionCoordinator>.Instance;
        private readonly ISyncStateStore _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        private readonly ISyncPairSettingsStore _syncPairs = syncPairs ?? throw new ArgumentNullException(nameof(syncPairs));
        private readonly Dictionary<Guid, WindowsCloudFilesConnection> _connections = [];

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await StopCoreAsync(cancellationToken, throwOnFailure: true).ConfigureAwait(false);
                try
                {
                    await _syncPairs.InitializeAsync(cancellationToken).ConfigureAwait(false);
                    IReadOnlyList<SyncPairSettings> syncPairs = await _syncPairs
                        .ListAsync(cancellationToken)
                        .ConfigureAwait(false);
                    foreach (SyncPairSettings syncPair in syncPairs.Where(RequiresCloudFilesConnection))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await TryConnectAsync(syncPair, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch
                {
                    await StopCoreAsync(CancellationToken.None, throwOnFailure: false).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await StopCoreAsync(cancellationToken, throwOnFailure: true).ConfigureAwait(false);
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }

        public async Task EnsureConnectedAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            if (!RequiresCloudFilesConnection(syncPair))
            {
                return;
            }

            await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_connections.ContainsKey(syncPair.Id))
                {
                    await ConnectAsync(syncPair, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }

        private async Task TryConnectAsync(SyncPairSettings syncPair, CancellationToken cancellationToken)
        {
            try
            {
                await ConnectAsync(syncPair, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(
                    exception,
                    "Failed to connect Windows Cloud Files sync root for {SyncPairId} at {LocalRootPath}.",
                    syncPair.Id,
                    syncPair.LocalRootPath);
            }
        }

        private async Task ConnectAsync(SyncPairSettings syncPair, CancellationToken cancellationToken)
        {
            await RequireReconcileIfRootWasReplacedAsync(syncPair, cancellationToken).ConfigureAwait(false);
            ConnectIfAvailable(syncPair);
        }

        private async Task RequireReconcileIfRootWasReplacedAsync(
            SyncPairSettings syncPair,
            CancellationToken cancellationToken)
        {
            if (!Directory.Exists(syncPair.LocalRootPath)
                || _cloudFiles.IsSyncRootRegistered(syncPair))
            {
                return;
            }

            string syncPairId = syncPair.Id.ToString("D");
            await _stateStore.InitializeAsync(cancellationToken).ConfigureAwait(false);
            SyncChangeCursor cursor = await _stateStore
                .GetChangeCursorAsync(syncPairId, cancellationToken)
                .ConfigureAwait(false);
            if (!cursor.HasCompletedFullReconcile)
            {
                return;
            }

            await _stateStore.RequireFullReconcileAsync(syncPairId, cancellationToken).ConfigureAwait(false);
            _logger.LogWarning(
                "Local folder {LocalRootPath} for {SyncPairId} is no longer the connected sync root. Its files will be restored.",
                syncPair.LocalRootPath,
                syncPair.Id);
        }

        private void ConnectIfAvailable(SyncPairSettings syncPair)
        {
            try
            {
                WindowsCloudFilesConnection connection = _cloudFiles.ConnectSyncRoot(syncPair, _callbackHandler);
                _connections[syncPair.Id] = connection;
                _logger.LogInformation(
                    "Connected Windows Cloud Files sync root for {SyncPairId} at {LocalRootPath}.",
                    syncPair.Id,
                    connection.LocalRootPath);
            }
            catch (DirectoryNotFoundException exception)
            {
                _logger.LogWarning(
                    exception,
                    "Skipped connecting unavailable local folder {LocalRootPath} for {SyncPairId}.",
                    syncPair.LocalRootPath,
                    syncPair.Id);
            }
        }

        private static bool RequiresCloudFilesConnection(SyncPairSettings syncPair)
        {
            return syncPair.IsEnabled && syncPair.Mode == SyncPairMode.WindowsVirtualFiles;
        }

        private Task StopCoreAsync(CancellationToken cancellationToken, bool throwOnFailure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_connections.Count == 0)
            {
                return Task.CompletedTask;
            }

            List<Exception>? failures = null;
            foreach ((Guid syncPairId, WindowsCloudFilesConnection connection) in _connections.ToArray().Reverse())
            {
                try
                {
                    connection.Dispose();
                    _logger.LogInformation(
                        "Disconnected Windows Cloud Files sync root for {SyncPairId} at {LocalRootPath}.",
                        syncPairId,
                        connection.LocalRootPath);
                }
                catch (Exception exception)
                {
                    _logger.LogError(
                        exception,
                        "Failed to disconnect Windows Cloud Files sync root for {SyncPairId} at {LocalRootPath}.",
                        syncPairId,
                        connection.LocalRootPath);
                    (failures ??= []).Add(exception);
                }
            }

            _connections.Clear();
            if (throwOnFailure && failures is { Count: > 0 })
            {
                throw new AggregateException(
                    "One or more Windows Cloud Files sync roots failed to disconnect.",
                    failures);
            }

            return Task.CompletedTask;
        }
    }
}
