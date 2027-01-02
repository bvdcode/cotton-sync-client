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
                _unresolvedChanges = coversWholeFolder || _unresolvedChanges is null
                    ? null
                    : ExceptCompleted(_unresolvedChanges, completed);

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
                : BoundPendingRequest(_unresolvedChanges.Merge(request));
        }

        private void ClearUnresolvedFailures()
        {
            _unresolvedChanges = null;
            _unresolvedFolderPass = null;
        }

        private static SyncRunRequest? ExceptCompleted(SyncRunRequest changes, SyncRunRequest completed)
        {
            LocalPathRename[] renames = changes.LocalRenames.Except(completed.LocalRenames).ToArray();
            HashSet<string> completedPaths = new(completed.LocalChangedPaths, StringComparer.OrdinalIgnoreCase);
            completedPaths.ExceptWith(changes.LocalDeletedPaths.Except(
                completed.LocalDeletedPaths, StringComparer.OrdinalIgnoreCase));
            completedPaths.ExceptWith(renames.SelectMany(static rename => new[] { rename.SourcePath, rename.TargetPath }));
            string[] paths = changes.LocalChangedPaths.Where(path => !completedPaths.Contains(path)).ToArray();
            return paths.Length == 0
                ? null
                : SyncRunRequest.ForLocalChangedPaths(
                    paths,
                    changes.LocalDeletedPaths.Where(path => !completedPaths.Contains(path)),
                    changes.Causes,
                    renames);
        }
    }
}
