// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Microsoft.Extensions.Logging;

namespace Cotton.Sync.App.Runners
{
    public partial class SyncPairRunner
    {
        /// <inheritdoc />
        public async Task SyncNowAsync(CancellationToken cancellationToken = default)
        {
            await SyncNowAsync(SyncRunRequest.Full, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task SyncNowAsync(SyncRunRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!_requestQueue.TryStart(request))
            {
                return;
            }

            await ProcessRequestsAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task RetryPendingLocalFilesAsync(CancellationToken cancellationToken = default)
        {
            if (_requestQueue.TryStartPendingFiles())
            {
                await ProcessRequestsAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task ProcessRequestsAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    SyncRunRequest activeRequest = _requestQueue.GetActiveRequest();
                    try
                    {
                        await RunSingleSyncAsync(activeRequest, cancellationToken).ConfigureAwait(false);
                    }
                    catch (LocalFilesPendingException exception)
                    {
                        _requestQueue.RetainPendingFiles(exception.RetryRequest);
                    }
                    catch (MissingOnlineOnlyFilesException exception)
                    {
                        if (!_requestQueue.TryProcessQueuedChanges(exception))
                        {
                            throw;
                        }
                        _logger.LogInformation("Processing queued local changes before rechecking {Count} online-only paths.",
                            exception.Paths.Count);
                        continue;
                    }
                    if (!_requestQueue.CompletePassOrTakeQueued())
                    {
                        return;
                    }
                }
            }
            catch (Exception exception)
            {
                _requestQueue.FinishAfterFailure(exception);
                throw;
            }
        }
    }
}
