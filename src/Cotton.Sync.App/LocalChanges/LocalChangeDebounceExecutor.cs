// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Microsoft.Extensions.Logging;

namespace Cotton.Sync.App.LocalChanges
{
    internal class LocalChangeDebounceExecutor(
        LocalChangeSyncCoordinator owner,
        TimeSpan debounceInterval,
        SyncRequestConnectionRetry syncRequest,
        ILogger logger)
    {
        private readonly TimeSpan _debounceInterval = debounceInterval;
        private readonly ILogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        private readonly LocalChangeSyncCoordinator _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        private readonly SyncRequestConnectionRetry _syncRequest = syncRequest ?? throw new ArgumentNullException(nameof(syncRequest));

        public async Task RunAsync(Guid syncPairId, PendingLocalSyncRequest request)
        {
            try
            {
                while (true)
                {
                    string changedPath = await WaitForQuietPathAsync(syncPairId, request).ConfigureAwait(false);
                    if (!_owner.TryCreateSyncDispatch(
                            syncPairId,
                            request,
                            out changedPath,
                            out int dispatchedChangeVersion,
                            out SyncRunRequest? syncRequest))
                    {
                        return;
                    }

                    _logger.LogInformation(
                        "Requesting local-change sync for {SyncPairId} with origin {ChangeOrigin} after change at {ChangedPath}.",
                        syncPairId,
                        "user-or-external",
                        changedPath);
                    if (syncRequest is null)
                    {
                        _logger.LogWarning(
                            "Ignoring local-change sync for {SyncPairId} because no changed path belongs to its local root.",
                            syncPairId);
                        return;
                    }

                    bool accepted = await TryRequestSyncAsync(syncPairId, syncRequest, request.Cancellation.Token)
                        .ConfigureAwait(false);
                    if (_owner.TryCompleteDispatch(
                            syncPairId,
                            request,
                            dispatchedChangeVersion,
                            accepted ? null : syncRequest))
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Failed to request local-change sync for {SyncPairId}.", syncPairId);
            }
            finally
            {
                _owner.CompletePendingSync(syncPairId, request);
                request.Cancellation.Dispose();
            }
        }

        private async Task<bool> TryRequestSyncAsync(
            Guid syncPairId,
            SyncRunRequest syncRequest,
            CancellationToken cancellationToken)
        {
            try
            {
                await _syncRequest.RequestAsync(syncPairId, syncRequest, "Local-change sync", cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }
            catch (LocalFilesPendingException exception)
            {
                _logger.LogInformation(exception, "Local-change sync for {SyncPairId} waits for local files.", syncPairId);
                return true;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(exception, "Local-change sync for {SyncPairId} failed.", syncPairId);
                return false;
            }
        }

        private async Task<string> WaitForQuietPathAsync(Guid syncPairId, PendingLocalSyncRequest request)
        {
            while (true)
            {
                int observedChangeVersion = _owner.GetChangeVersion(request);
                TimeSpan remainingMaxDelay = _owner.GetRemainingMaxDebounceDelay(request);
                if (remainingMaxDelay <= TimeSpan.Zero)
                {
                    return _owner.TryGetCurrentChangedPath(syncPairId, request, out string currentPath)
                        ? currentPath
                        : string.Empty;
                }

                TimeSpan delay = remainingMaxDelay < _debounceInterval
                    ? remainingMaxDelay
                    : _debounceInterval;
                await Task.Delay(delay, request.Cancellation.Token).ConfigureAwait(false);
                if (_owner.TryGetQuietChangedPath(
                    syncPairId,
                    request,
                    observedChangeVersion,
                    out string changedPath))
                {
                    return changedPath;
                }
            }
        }
    }
}
