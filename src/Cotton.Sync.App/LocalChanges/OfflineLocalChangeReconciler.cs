// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Microsoft.Extensions.Logging;

namespace Cotton.Sync.App.LocalChanges
{
    internal class OfflineLocalChangeReconciler(
        ILocalOfflineChangeDetector detector,
        SyncRequestConnectionRetry syncRequest,
        ILogger logger)
    {
        private readonly ILocalOfflineChangeDetector _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        private readonly ILogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        private readonly SyncRequestConnectionRetry _syncRequest = syncRequest ?? throw new ArgumentNullException(nameof(syncRequest));

        public async Task ReconcileAsync(SyncPairSettings syncPair, CancellationToken cancellationToken)
        {
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles)
            {
                return;
            }

            SyncRunRequest? request;
            try
            {
                request = await DetectAsync(syncPair, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (request is null)
            {
                return;
            }

            _logger.LogInformation(
                "Requesting startup local-change reconciliation for {SyncPairId}; full={IsFull}; requested paths={RequestedPathCount}; paths={ChangedPathPreview}.",
                syncPair.Id,
                request.IsFull,
                request.LocalChangedPaths.Count,
                string.Join(", ", request.LocalChangedPaths.Take(8)));
            try
            {
                await _syncRequest.RequestAsync(
                        syncPair.Id,
                        request,
                        "Startup local-change reconciliation",
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Startup local-change reconciliation failed for {SyncPairId}.",
                    syncPair.Id);
            }
        }

        private async Task<SyncRunRequest?> DetectAsync(
            SyncPairSettings syncPair,
            CancellationToken cancellationToken)
        {
            try
            {
                return await _detector.DetectAsync(syncPair, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(
                    exception,
                    "Failed to inspect local changes made while sync was stopped for {SyncPairId}; requesting a full recovery pass.",
                    syncPair.Id);
                return SyncRunRequest.ForFull(SyncRunCause.LocalWatcherError);
            }
        }
    }
}
