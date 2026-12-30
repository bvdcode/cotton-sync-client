// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.App.Runners
{
    internal partial class SyncPairRequestQueue
    {
        private SyncRunRequest? _unresolvedChanges;
        private SyncRunRequest? _unresolvedFolderPass;

        public bool TryResolveEarlierFailures(SyncRunRequest completed, SyncPairMode mode)
        {
            lock (_gate)
            {
                bool coversWholeFolder = completed.IsFull
                    && (mode == SyncPairMode.FullMirror
                        || !RemoteChangeScopedSyncPlanner.CanScopeFullRequest(completed.Causes));
                if (coversWholeFolder || (_unresolvedChanges is not null && ContainsChanges(completed, _unresolvedChanges)))
                {
                    _unresolvedChanges = null;
                }

                if (coversWholeFolder
                    || (completed.IsFull && _unresolvedFolderPass is not null
                        && RemoteChangeScopedSyncPlanner.CanScopeFullRequest(_unresolvedFolderPass.Causes)))
                {
                    _unresolvedFolderPass = null;
                }

                return _unresolvedChanges is null && _unresolvedFolderPass is null;
            }
        }

        private void RetainUnresolvedFailure(SyncRunRequest failed)
        {
            if (failed.LocalChangedPaths.Count > 0)
            {
                SyncRunRequest changes = SyncRunRequest.ForLocalChangedPaths(
                    failed.LocalChangedPaths, failed.LocalDeletedPaths, SyncRunCause.LocalChange, failed.LocalRenames);
                _unresolvedChanges = _unresolvedChanges?.Merge(changes) ?? changes;
            }

            if (failed.IsFull)
            {
                SyncRunRequest folderPass = SyncRunRequest.ForFull(failed.Causes & ~SyncRunCause.LocalChange);
                _unresolvedFolderPass = _unresolvedFolderPass?.Merge(folderPass) ?? folderPass;
            }
        }

        private SyncRunRequest IncludeUnresolvedChanges(SyncRunRequest request)
        {
            const SyncRunCause retryCauses = SyncRunCause.Periodic
                | SyncRunCause.Resume
                | SyncRunCause.CheckNow
                | SyncRunCause.Manual;
            return _unresolvedChanges is null
                || !request.IsFull
                || request.ApprovedRemoteDeletePlan is not null
                || (request.Causes & retryCauses) == SyncRunCause.None
                ? request
                : BoundPendingRequest(request.Merge(_unresolvedChanges));
        }

        private void ClearUnresolvedFailures()
        {
            _unresolvedChanges = null;
            _unresolvedFolderPass = null;
        }

        private static bool ContainsChanges(SyncRunRequest completed, SyncRunRequest changes)
        {
            return changes.LocalChangedPaths.Count <= completed.LocalChangedPaths.Count
                && changes.LocalChangedPaths.All(
                    completed.LocalChangedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase).Contains)
                && changes.LocalRenames.All(completed.LocalRenames.Contains);
        }
    }
}
