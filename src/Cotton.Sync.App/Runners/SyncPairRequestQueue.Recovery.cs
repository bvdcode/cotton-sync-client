// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.Runners
{
    internal partial class SyncPairRequestQueue
    {
        private bool _verifyAfterChanges;

        public bool TryProcessQueuedChanges(MissingOnlineOnlyFilesException exception)
        {
            lock (_gate)
            {
                SyncRunRequest? pending = _pendingRequest;
                if (_isBlocked || pending is null || pending.ApprovedRemoteDeletePlan is not null
                    || !HasLocalEvidence(pending))
                {
                    return false;
                }

                if (!TryRetainMissingPaths(exception))
                {
                    return false;
                }

                _activeRequest = TakeNextPending();
                _verifyAfterChanges = true;
                return true;
            }
        }

        private bool TryRetainMissingPaths(MissingOnlineOnlyFilesException exception)
        {
            if (_actionRequiredRequest is { MissingOnlineOnlyPaths.Count: 0 })
            {
                return false;
            }

            IReadOnlyList<string> paths = exception.Paths;
            if (_activeRequest is { MissingOnlineOnlyPaths.Count: 0 }
                && _actionRequiredRequest is { } previouslyMissing)
            {
                paths = previouslyMissing.MissingOnlineOnlyPaths.Union(paths, StringComparer.OrdinalIgnoreCase)
                    .Take(SyncRunScope.MaximumMissingOnlineOnlyPaths + 1).ToArray();
            }

            if (paths.Count > SyncRunScope.MaximumMissingOnlineOnlyPaths)
            {
                _actionRequiredRequest = SyncRunRequest.Full;
                return false;
            }

            _actionRequiredRequest = SyncRunRequest.ForMissingOnlineOnlyFiles(paths);
            return true;
        }

        private SyncRunRequest ResolveRetry(SyncRunRequest request)
        {
            if (_actionRequiredRequest is null || request.ApprovedRemoteDeletePlan is not null)
            {
                return request;
            }

            if (_actionRequiredRequest.MissingOnlineOnlyPaths.Count == 0)
            {
                return (request.Causes & SyncRunCause.CheckNow) != SyncRunCause.None
                    ? request.Merge(SyncRunRequest.ForFull(SyncRunCause.Manual))
                    : request;
            }

            if ((request.Causes & SyncRunCause.CheckNow) != SyncRunCause.None
                || TouchesMissingPaths(request, _actionRequiredRequest.MissingOnlineOnlyPaths))
            {
                _verifyAfterChanges = true;
            }

            return request;
        }

        private static bool TouchesMissingPaths(SyncRunRequest request, IReadOnlyList<string> missingPaths)
        {
            if (!HasLocalEvidence(request))
            {
                return false;
            }

            HashSet<string> changed = new(request.LocalChangedPaths, StringComparer.OrdinalIgnoreCase);
            foreach (LocalPathRename rename in request.LocalRenames)
            {
                changed.Add(rename.SourcePath);
                changed.Add(rename.TargetPath);
            }

            foreach (string path in missingPaths)
            {
                string candidate = path;
                while (candidate.Length > 0)
                {
                    if (changed.Contains(candidate))
                    {
                        return true;
                    }
                    int separator = candidate.LastIndexOf('/');
                    if (separator < 0)
                    {
                        break;
                    }

                    candidate = candidate[..separator];
                }
            }

            return false;
        }

        private bool ShouldVerifyMissingFiles()
        {
            return _verifyAfterChanges && _actionRequiredRequest is { MissingOnlineOnlyPaths.Count: > 0 };
        }

        private static bool HasLocalEvidence(SyncRunRequest request)
        {
            return request.LocalChangedPaths.Count > 0 || request.LocalRenames.Count > 0;
        }

        private void RetainLocalChangesForResume()
        {
            SyncRunRequest? pending = TakeNextPending();
            SyncRunRequest? interrupted = _activeRequest ?? _failedRequest;
            if (interrupted is not null)
            {
                RetainLocalRequest(interrupted);
            }
            if (pending is not null)
            {
                RetainLocalRequest(pending);
            }
            if (_actionRequiredRequest is { MissingOnlineOnlyPaths.Count: 0 })
            {
                _actionRequiredRequest = null;
            }
            _failedRequest = null;
        }

        private void RetainLocalRequest(SyncRunRequest request)
        {
            if ((request.Causes & SyncRunCause.LocalChangeOverflow) != 0)
            {
                QueuePending(SyncRunRequest.ForFull(SyncRunCause.LocalChangeOverflow, localRenames: request.LocalRenames));
            }
            else if (request.LocalChangedPaths.Count > 0)
            {
                QueuePending(SyncRunRequest.ForLocalChangedPaths(
                    request.LocalChangedPaths, request.LocalDeletedPaths, SyncRunCause.LocalChange, request.LocalRenames));
            }
            else if (request.LocalRenames.Count > 0)
            {
                QueuePending(SyncRunRequest.ForFull(SyncRunCause.LocalRenameRecovery, localRenames: request.LocalRenames));
            }
        }
    }
}
