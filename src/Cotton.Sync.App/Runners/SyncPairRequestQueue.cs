// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync;
using Cotton.Sync.Remote;

namespace Cotton.Sync.App.Runners
{
    internal partial class SyncPairRequestQueue(bool isBlocked)
    {
        private readonly object _gate = new();
        private CancellationTokenSource? _activeCancellation;
        private ActiveSyncCancellationReason _activeCancellationReason;
        private SyncRunRequest? _actionRequiredRequest;
        private SyncRunRequest? _activeRequest;
        private SyncRunRequest? _failedRequest;
        private bool _isBlocked = isBlocked;
        private SyncRunRequest? _pendingRequest;
        private bool _queueWhileBlocked;

        public bool IsBlocked
        {
            get
            {
                lock (_gate)
                {
                    return _isBlocked;
                }
            }
        }

        public bool TryStart(SyncRunRequest request)
        {
            lock (_gate)
            {
                if (_isBlocked)
                {
                    if (_queueWhileBlocked)
                    {
                        QueuePending(request);
                    }

                    return false;
                }

                if (_activeRequest is not null)
                {
                    QueuePending(request);
                    PreemptBackgroundFullSyncIfRequired();
                    return false;
                }

                ActivateRequest(request);
                return true;
            }
        }

        private void ActivateRequest(SyncRunRequest request)
        {
            request = IncludeUnresolvedChanges(IncludePendingFiles(request));
            if (request.ApprovedRemoteDeletePlan is not null && _actionRequiredRequest is { MissingOnlineOnlyPaths.Count: 0 })
            {
                _activeRequest = _actionRequiredRequest.WithApprovedRemoteDeletePlan(
                    request.ApprovedRemoteDeletePlan);
                _actionRequiredRequest = null;
                _failedRequest = null;
                return;
            }

            if (_failedRequest is null)
            {
                _activeRequest = ResolveRetry(request);
                return;
            }

            SyncRunRequest failedRequest = _failedRequest;
            bool mergeRequest = failedRequest.IsFull == request.IsFull
                && failedRequest.MissingOnlineOnlyPaths.Count == 0
                && request.MissingOnlineOnlyPaths.Count == 0;
            _activeRequest = mergeRequest ? BoundPendingRequest(failedRequest.Merge(request)) : failedRequest;
            _failedRequest = null;
            if (!mergeRequest)
            {
                QueuePending(request);
            }
        }

        public SyncRunRequest GetActiveRequest()
        {
            lock (_gate)
            {
                return _activeRequest
                    ?? throw new InvalidOperationException("A running sync loop must have an active request.");
            }
        }

        public bool CompletePassOrTakeQueued()
        {
            lock (_gate)
            {
                if (_isBlocked)
                {
                    FinishLoop();
                    return false;
                }

                if (ShouldClearActionRequiredRequest(_activeRequest))
                {
                    _actionRequiredRequest = null;
                }

                CompletePendingFilesPass();
                SyncRunRequest? nextRequest = TakeNextPending();
                if (nextRequest is not null)
                {
                    _activeRequest = ResolveRetry(IncludeUnresolvedChanges(IncludePendingFiles(nextRequest)));
                    return true;
                }

                if (ShouldVerifyMissingFiles())
                {
                    _activeRequest = _actionRequiredRequest;
                    return true;
                }

                FinishLoop();
                return false;
            }
        }

        public void FinishAfterFailure(Exception exception)
        {
            lock (_gate)
            {
                if (exception is MissingOnlineOnlyFilesException missing)
                {
                    TryRetainMissingPaths(missing);
                }
                else if (exception is SyncActionRequiredException)
                {
                    _actionRequiredRequest = _activeRequest;
                }
                bool isTransient = SyncFailureClassifier.IsTransientSyncFailure(exception);
                _failedRequest = isTransient && !IsPendingFilesPass() ? _activeRequest : null;
                if (!isTransient)
                {
                    CompletePendingFilesPass();
                    if (_activeRequest is not null
                        && exception is not (MissingOnlineOnlyFilesException or OperationCanceledException))
                    {
                        RetainUnresolvedFailure(_activeRequest);
                    }
                }

                if (_failedRequest?.IsFull == true && _pendingRequest?.IsFull == true)
                {
                    _failedRequest = BoundPendingRequest(_failedRequest.Merge(_pendingRequest));
                    _pendingRequest = null;
                }

                FinishLoop();
            }
        }

        public void Cancel(ActiveSyncCancellationReason reason)
        {
            lock (_gate)
            {
                CancelCore(reason);
            }
        }

        public void RequeueSupersededRequest()
        {
            lock (_gate)
            {
                if (_activeRequest is not null
                    && _activeCancellationReason == ActiveSyncCancellationReason.Superseded)
                {
                    QueuePending(_activeRequest);
                }
            }
        }

        public void SetActiveCancellation(CancellationTokenSource cancellation)
        {
            lock (_gate)
            {
                _activeCancellation = cancellation;
                PreemptBackgroundFullSyncIfRequired();
            }
        }

        public void ClearActiveCancellation(CancellationTokenSource cancellation)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeCancellation, cancellation))
                {
                    _activeCancellation = null;
                    _activeCancellationReason = ActiveSyncCancellationReason.None;
                }
            }
        }

        public bool IsActiveCancellation(
            CancellationTokenSource cancellation,
            ActiveSyncCancellationReason reason)
        {
            lock (_gate)
            {
                return ReferenceEquals(_activeCancellation, cancellation)
                    && _activeCancellationReason == reason;
            }
        }

        public void SetBlocked(bool isBlocked, bool queueIncomingRequests = false)
        {
            lock (_gate)
            {
                _isBlocked = isBlocked;
                _queueWhileBlocked = isBlocked && queueIncomingRequests;
                if (isBlocked)
                {
                    if (queueIncomingRequests)
                    {
                        RetainLocalChangesForResume();
                        return;
                    }
                    _actionRequiredRequest = null;
                    _failedRequest = null;
                    _pendingFilesRequest = null;
                    _pendingRequest = null;
                    ClearUnresolvedFailures();
                }
            }
        }

        private void QueuePending(SyncRunRequest request)
        {
            _pendingRequest = BoundPendingRequest(_pendingRequest?.Merge(request) ?? request);
        }

        private void PreemptBackgroundFullSyncIfRequired()
        {
            const SyncRunCause backgroundCauses = SyncRunCause.Periodic
                | SyncRunCause.RealtimeRemoteChange
                | SyncRunCause.Resume;
            bool hasPendingLocalChanges = _pendingRequest is { IsFull: false }
                or { LocalChangedPaths.Count: > 0 } or { LocalRenames.Count: > 0 };
            if (hasPendingLocalChanges
                && _activeRequest is { IsFull: true } activeRequest
                && (activeRequest.Causes & ~backgroundCauses) == SyncRunCause.None)
            {
                CancelCore(ActiveSyncCancellationReason.Superseded);
            }
        }

        private void CancelCore(ActiveSyncCancellationReason reason)
        {
            if (_activeCancellation is null)
            {
                return;
            }

            _activeCancellationReason = reason;
            _activeCancellation.Cancel();
        }

        private SyncRunRequest? TakeNextPending()
        {
            SyncRunRequest? request = _pendingRequest;
            _pendingRequest = null;
            return request;
        }

        private void FinishLoop()
        {
            _activeRequest = null;
            _verifyAfterChanges = false;
        }

        private static bool ShouldClearActionRequiredRequest(SyncRunRequest? request)
        {
            return request is not null
                && (request.MissingOnlineOnlyPaths.Count > 0
                    || request.ApprovedRemoteDeletePlan is not null
                    || (request.IsFull && (request.Causes & SyncRunCause.Manual) != SyncRunCause.None));
        }

        private static SyncRunRequest BoundPendingRequest(SyncRunRequest request)
        {
            bool scopeOverflowed = request.LocalChangedPaths.Count > SyncRunRequest.MaximumQueuedScopedPaths
                || (request.IsFull && (request.Causes & SyncRunCause.LocalChangeOverflow) != SyncRunCause.None);
            return scopeOverflowed
                ? SyncRunRequest.ForFull(request.Causes | SyncRunCause.LocalChangeOverflow,
                    request.IsFull ? request.ApprovedRemoteDeletePlan : null, request.LocalRenames)
                : request;
        }
    }
}
