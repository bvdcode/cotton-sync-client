// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.Runners
{
    internal partial class SyncPairRequestQueue
    {
        private SyncRunRequest? _pendingFilesRequest;

        public bool HasPendingFiles
        {
            get
            {
                lock (_gate)
                {
                    return _pendingFilesRequest is not null && !IsPendingFilesPass();
                }
            }
        }

        public void RetainPendingFiles(SyncRunRequest retryRequest)
        {
            lock (_gate)
            {
                if (_isBlocked && !_queueWhileBlocked)
                {
                    return;
                }

                _pendingFilesRequest = _pendingFilesRequest is null || IsPendingFilesPass()
                    ? BoundPendingRequest(retryRequest)
                    : BoundPendingRequest(_pendingFilesRequest.Merge(retryRequest));
            }
        }

        public bool TryStartPendingFiles()
        {
            lock (_gate)
            {
                if (_isBlocked || _activeRequest is not null || _pendingFilesRequest is null)
                {
                    return false;
                }

                _activeRequest = _pendingFilesRequest;
                return true;
            }
        }

        private bool IsPendingFilesPass()
        {
            return ReferenceEquals(_pendingFilesRequest, _activeRequest);
        }

        private void CompletePendingFilesPass()
        {
            if (IsPendingFilesPass())
            {
                _pendingFilesRequest = null;
            }
        }

        private SyncRunRequest IncludePendingFiles(SyncRunRequest request)
        {
            if (_pendingFilesRequest is null
                || request.ApprovedRemoteDeletePlan is not null
                || (!request.IsFull && !request.ConcernsSamePlaces(_pendingFilesRequest)))
            {
                return request;
            }

            SyncRunRequest combined = BoundPendingRequest(_pendingFilesRequest.Merge(request));
            _pendingFilesRequest = null;
            return combined;
        }
    }
}
