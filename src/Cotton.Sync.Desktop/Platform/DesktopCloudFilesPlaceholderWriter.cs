// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class DesktopCloudFilesPlaceholderWriter :
        IRemoteFilePlaceholderBatchWriter,
        ILocalPlaceholderFileIdReader,
        ILocalPlaceholderDirectoryIdReader,
        IRemoteFilePlaceholderPopulationObserver,
        IRemoteFileMaterializationObserver,
        IRemoteDirectoryMaterializationObserver,
        IRemoteDirectoryTreePopulationObserver
    {
        private readonly Func<SyncPairModeCapabilitySnapshot> _getCapabilities;
        private readonly WindowsVirtualFilesRootSafetyPolicy _rootSafety;
        private readonly IWindowsCloudFilesAdapter _cloudFilesAdapter;
        private readonly ILocalChangeSuppression? _localChangeSuppression;
        private readonly ILogger<DesktopCloudFilesPlaceholderWriter> _logger;
        private readonly ILocalProviderFileMarker? _providerFileMarker;
        private volatile SyncPairModeCapabilitySnapshot? _confirmedCapabilities;

        public DesktopCloudFilesPlaceholderWriter(
            WindowsVirtualFilesRootSafetyPolicy? rootSafety = null,
            IWindowsCloudFilesAdapter? cloudFilesAdapter = null,
            Func<SyncPairModeCapabilitySnapshot>? getCapabilities = null,
            ILocalChangeSuppression? localChangeSuppression = null,
            ILogger<DesktopCloudFilesPlaceholderWriter>? logger = null,
            ILocalProviderFileMarker? providerFileMarker = null)
        {
            _rootSafety = rootSafety ?? new WindowsVirtualFilesRootSafetyPolicy();
            _cloudFilesAdapter = cloudFilesAdapter ?? new WindowsCloudFilesAdapter(_rootSafety);
            _getCapabilities = getCapabilities ?? DesktopCloudFilesCapabilities.CreateSyncPairModeCapabilities;
            _localChangeSuppression = localChangeSuppression;
            _logger = logger ?? NullLogger<DesktopCloudFilesPlaceholderWriter>.Instance;
            _providerFileMarker = providerFileMarker;
        }

        private SyncPairModeCapabilitySnapshot GetCapabilities()
        {
            if (_confirmedCapabilities is { } confirmed)
            {
                return confirmed;
            }

            SyncPairModeCapabilitySnapshot capabilities = _getCapabilities();
            if (capabilities.IsWindowsVirtualFilesSupported)
            {
                _confirmedCapabilities = capabilities;
            }

            return capabilities;
        }

        public Task<RemoteFilePlaceholderResult> CreatePlaceholderAsync(
            RemoteFilePlaceholderRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();

            SyncPairModeCapabilitySnapshot capabilities = GetCapabilities();
            if (!capabilities.IsWindowsVirtualFilesSupported)
            {
                throw new RemoteFilePlaceholderUnavailableException(
                    request.RelativePath,
                    capabilities.GetUnsupportedMessage(SyncPairMode.WindowsVirtualFiles));
            }

            WindowsVirtualFilesRootSafetyResult safety = _rootSafety.Validate(request.LocalRootPath);
            if (!safety.IsSafe)
            {
                throw new RemoteFilePlaceholderUnavailableException(request.RelativePath, safety.Details);
            }

            try
            {
                SuppressProviderWrite(request.SyncPairId, safety.FullPath, request.RelativePath);
                return Task.FromResult(_cloudFilesAdapter.CreateFilePlaceholder(request));
            }
            catch (WindowsCloudFilesNativeException exception)
                when (WindowsCloudFilesNativeOperationExecutor.IsSharingViolation(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Windows Cloud Files placeholder update is waiting for access to {RelativePath}.",
                    request.RelativePath);
                throw new LocalFileUnavailableException(
                    request.RelativePath,
                    Path.Combine(safety.FullPath, request.RelativePath.Replace('/', Path.DirectorySeparatorChar)),
                    exception,
                    requiresExclusiveAccess: true);
            }
            catch (Exception exception)
                when (request.MustExist && WindowsCloudFilesNativeException.IndicatesMissingPath(exception))
            {
                _logger.LogInformation(
                    exception,
                    "The Windows Cloud Files placeholder left {RelativePath} before it was refreshed.",
                    request.RelativePath);
                throw new LocalPlaceholderMissingException(request.RelativePath, exception);
            }
            catch (Exception exception) when (IsRecoverablePlaceholderFailure(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Windows Cloud Files placeholder creation failed for {RelativePath}.",
                    request.RelativePath);
                throw new RemoteFilePlaceholderUnavailableException(request.RelativePath, exception.Message);
            }
        }

        public Task<IReadOnlyList<RemoteFilePlaceholderBatchResult>> CreatePlaceholdersAsync(
            IReadOnlyList<RemoteFilePlaceholderRequest> requests,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(requests);
            cancellationToken.ThrowIfCancellationRequested();
            if (requests.Count == 0)
            {
                return Task.FromResult<IReadOnlyList<RemoteFilePlaceholderBatchResult>>([]);
            }

            SyncPairModeCapabilitySnapshot capabilities = GetCapabilities();
            if (!capabilities.IsWindowsVirtualFilesSupported)
            {
                return Task.FromResult<IReadOnlyList<RemoteFilePlaceholderBatchResult>>(
                    requests
                        .Select(request => RemoteFilePlaceholderBatchResult.Unavailable(
                            request,
                            capabilities.GetUnsupportedMessage(SyncPairMode.WindowsVirtualFiles)))
                        .ToArray());
            }

            Dictionary<string, WindowsVirtualFilesRootSafetyResult> validatedRoots = new(StringComparer.Ordinal);
            foreach (RemoteFilePlaceholderRequest request in requests)
            {
                WindowsVirtualFilesRootSafetyResult safety = _rootSafety.Validate(request.LocalRootPath, validatedRoots);
                if (!safety.IsSafe)
                {
                    return Task.FromResult<IReadOnlyList<RemoteFilePlaceholderBatchResult>>(
                        requests
                            .Select(item => RemoteFilePlaceholderBatchResult.Unavailable(item, safety.Details))
                            .ToArray());
                }

                SuppressProviderWrite(request.SyncPairId, safety.FullPath, request.RelativePath);
            }

            try
            {
                IReadOnlyList<RemoteFilePlaceholderResult> placeholders = _cloudFilesAdapter.CreateFilePlaceholders(requests);
                if (placeholders.Count != requests.Count)
                {
                    throw new InvalidOperationException("Cloud Files adapter returned a different number of placeholder results.");
                }

                RemoteFilePlaceholderBatchResult[] results = new RemoteFilePlaceholderBatchResult[requests.Count];
                for (int index = 0; index < requests.Count; index++)
                {
                    results[index] = RemoteFilePlaceholderBatchResult.Success(requests[index], placeholders[index]);
                }

                return Task.FromResult<IReadOnlyList<RemoteFilePlaceholderBatchResult>>(results);
            }
            catch (Exception exception) when (IsRecoverablePlaceholderFailure(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Windows Cloud Files batch placeholder creation failed for {PlaceholderCount} placeholders.",
                    requests.Count);
                return CreatePlaceholdersIndividuallyAfterBatchFailureAsync(requests, cancellationToken);
            }
        }

        public IDisposable BeginPopulation(string syncPairIdValue, string localRootPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairIdValue);
            ArgumentException.ThrowIfNullOrWhiteSpace(localRootPath);
            if (_localChangeSuppression is null)
            {
                return NoopDisposable.Instance;
            }

            if (!Guid.TryParse(syncPairIdValue, out Guid syncPairId))
            {
                _logger.LogDebug(
                    "Skipping local watcher burst suppression because sync pair id is not a GUID.");
                return NoopDisposable.Instance;
            }

            return _localChangeSuppression.SuppressProviderWriteBurst(syncPairId, localRootPath);
        }

        public Task BeforeWriteFileAsync(
            RemoteFileMaterializationRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (_localChangeSuppression is null)
            {
                return Task.CompletedTask;
            }

            if (!Guid.TryParse(request.SyncPairId, out Guid syncPairId))
            {
                _logger.LogDebug(
                    "Skipping local watcher suppression for provider-created file {RelativePath} because sync pair id is not a GUID.",
                    request.RelativePath);
                return Task.CompletedTask;
            }

            _localChangeSuppression.SuppressProviderFileMaterialization(
                syncPairId,
                request.LocalRootPath,
                request.RelativePath,
                request.RemoteFile.SizeBytes,
                request.RemoteFile.UpdatedAt == default ? null : request.RemoteFile.UpdatedAt);
            return Task.CompletedTask;
        }

        public async Task AfterWriteFileAsync(
            RemoteFileMaterializationRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (_providerFileMarker is null)
            {
                return;
            }

            if (!Guid.TryParse(request.SyncPairId, out Guid syncPairId))
            {
                _logger.LogDebug(
                    "Skipping durable provider-created file marker for {RelativePath} because sync pair id is not a GUID.",
                    request.RelativePath);
                return;
            }

            await _providerFileMarker.MarkAsync(
                    syncPairId,
                    request.LocalRootPath,
                    request.RelativePath,
                    request.RemoteFile.ContentHash,
                    request.RemoteFile.SizeBytes,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        public Task BeforeCreateDirectoryAsync(
            RemoteDirectoryMaterializationRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureDirectoryPlaceholder(request, cancellationToken);
            return Task.CompletedTask;
        }

        public Task AfterCreateDirectoryAsync(
            RemoteDirectoryMaterializationRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureDirectoryPlaceholder(request, cancellationToken);
            return Task.CompletedTask;
        }

        public Task AfterDirectoryTreePopulationAsync(
            IReadOnlyList<RemoteDirectoryMaterializationRequest> directories,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(directories);
            if (directories.Count == 0)
            {
                return Task.CompletedTask;
            }

            Dictionary<string, RemoteDirectoryMaterializationRequest> uniqueDirectories = new(
                StringComparer.OrdinalIgnoreCase);
            foreach (RemoteDirectoryMaterializationRequest directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string normalizedPath = SyncPath.Normalize(directory.RelativePath);
                uniqueDirectories[SyncPath.ToKey(normalizedPath)] = directory with
                {
                    RelativePath = normalizedPath,
                };
            }

            foreach (RemoteDirectoryMaterializationRequest directory in uniqueDirectories.Values
                         .OrderByDescending(static request => GetDirectoryDepth(request.RelativePath))
                         .ThenBy(static request => request.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                EnsureDirectoryPlaceholder(directory, cancellationToken);
            }

            RemoteDirectoryMaterializationRequest first = uniqueDirectories.Values.First();
            if (TryCreateSyncPairSettings(first.SyncPairId, first.LocalRootPath,
                first.RemoteRootNodeId, out SyncPairSettings syncPair))
            {
                _cloudFilesAdapter.SetSyncRootInSyncState(syncPair);
            }

            return Task.CompletedTask;
        }

        private void EnsureDirectoryPlaceholder(
            RemoteDirectoryMaterializationRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(request.SyncPairId, out Guid syncPairId))
            {
                _logger.LogDebug(
                    "Skipping Cloud Files in-sync finalization for provider-created directory {RelativePath} because sync pair id is not a GUID.",
                    request.RelativePath);
                return;
            }

            try
            {
                SuppressProviderDirectoryWrite(request.SyncPairId, request.LocalRootPath, request.RelativePath);
                _cloudFilesAdapter.CreateDirectoryPlaceholder(request);
            }
            catch (Exception exception) when (IsRecoverablePlaceholderFailure(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Windows Cloud Files directory placeholder finalization failed for {RelativePath}.",
                    request.RelativePath);
                throw;
            }
        }

        private static int GetDirectoryDepth(string relativePath)
        {
            int depth = 1;
            foreach (char character in relativePath)
            {
                if (character == '/')
                {
                    depth++;
                }
            }

            return depth;
        }

        private async Task<IReadOnlyList<RemoteFilePlaceholderBatchResult>> CreatePlaceholdersIndividuallyAfterBatchFailureAsync(
            IReadOnlyList<RemoteFilePlaceholderRequest> requests,
            CancellationToken cancellationToken)
        {
            RemoteFilePlaceholderBatchResult[] results = new RemoteFilePlaceholderBatchResult[requests.Count];
            for (int index = 0; index < requests.Count; index++)
            {
                RemoteFilePlaceholderRequest request = requests[index];
                try
                {
                    RemoteFilePlaceholderResult placeholder =
                        await CreatePlaceholderAsync(request, cancellationToken).ConfigureAwait(false);
                    results[index] = RemoteFilePlaceholderBatchResult.Success(request, placeholder);
                }
                catch (RemoteFilePlaceholderUnavailableException exception)
                {
                    results[index] = RemoteFilePlaceholderBatchResult.Unavailable(request, exception.Reason);
                }
            }

            return results;
        }

        private static bool IsRecoverablePlaceholderFailure(Exception exception)
        {
            return exception is WindowsCloudFilesNativeException
                or InvalidOperationException
                or ArgumentException
                or IOException
                or UnauthorizedAccessException;
        }

        private void SuppressProviderWrite(string syncPairIdValue, string localRootPath, string relativePath)
        {
            if (_localChangeSuppression is null)
            {
                return;
            }

            if (!Guid.TryParse(syncPairIdValue, out Guid syncPairId))
            {
                _logger.LogDebug(
                    "Skipping local watcher suppression for provider write {RelativePath} because sync pair id is not a GUID.",
                    relativePath);
                return;
            }

            _localChangeSuppression.SuppressProviderOnlineOnlyWrite(syncPairId, localRootPath, relativePath);
        }

        private void SuppressProviderDirectoryWrite(
            string syncPairIdValue,
            string localRootPath,
            string relativePath)
        {
            if (_localChangeSuppression is null)
            {
                return;
            }

            if (!Guid.TryParse(syncPairIdValue, out Guid syncPairId))
            {
                _logger.LogDebug(
                    "Skipping local watcher suppression for provider directory {RelativePath} because sync pair id is not a GUID.",
                    relativePath);
                return;
            }

            _localChangeSuppression.SuppressProviderDirectoryWrite(syncPairId, localRootPath, relativePath);
        }

        private class NoopDisposable : IDisposable
        {
            public static NoopDisposable Instance { get; } = new();

            public void Dispose()
            {
            }
        }
    }
}
