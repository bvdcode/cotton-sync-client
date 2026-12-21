// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsVirtualFilesDehydrationPairWork
    {
        private void RestoreMissingTrackedPlaceholder(
            SyncPairSettings syncPair,
            SyncStateEntry state)
        {
            try
            {
                RemoteFilePlaceholderResult restored =
                    _cloudFiles.RestoreMissingFilePlaceholder(syncPair, state);
                state.PlaceholderIdentity = restored.PlaceholderIdentity;
                _diagnostics.Record(
                    "manual-always-keep-placeholder-repair",
                    "completed",
                    syncPair.Id.ToString("D"),
                    syncPair.LocalRootPath,
                    state.RelativePath,
                    "Restored a tracked placeholder that was missing when Explorer requested offline availability.");
            }
            catch (Exception exception)
            {
                string details = "Missing placeholder recovery failed during Explorer Always keep on this device: "
                    + exception.Message;
                RecordFailed(syncPair, state.RelativePath, details);
                throw;
            }
        }

        private static bool MustReconcileMissingFile(SyncStateEntry entry, SyncRunRequest request)
        {
            return entry.PlaceholderHydrationState == SyncPlaceholderHydrationState.Hydrated
                || request.LocalDeletedPaths.Any(path => IsSameOrDescendantPathKey(entry.RelativePath, path))
                || request.LocalRenames.Any(rename => IsSameOrDescendantPathKey(entry.RelativePath, rename.SourcePath));
        }

        private void ReconcileMissingPath(
            SyncPairSettings syncPair,
            WindowsVirtualFilesAvailabilityRun run,
            string relativePath,
            Exception? exception = null)
        {
            string key = SyncPath.ToKey(relativePath);
            run.HandledAvailabilityPathKeys.Add(key);
            run.IncompleteDirectoryKeys.Add(key);
            AddAncestorDirectoryKeys(relativePath, run.IncompleteDirectoryKeys);
            // A changed path can authorize a remote deletion. Preserve only observed removals and renames.
            if (run.Request.LocalDeletedPaths.Contains(relativePath, StringComparer.OrdinalIgnoreCase)
                || (run.Request.LocalChangedPaths.Contains(relativePath, StringComparer.OrdinalIgnoreCase)
                    && run.Request.LocalRenames.Any(rename => string.Equals(
                        rename.SourcePath, relativePath, StringComparison.OrdinalIgnoreCase))))
            {
                run.RemainingPaths.Add(relativePath);
            }
            _diagnostics.Record(
                "manual-availability",
                "skipped",
                syncPair.Id.ToString("D"),
                syncPair.LocalRootPath,
                relativePath,
                "The local path disappeared during availability processing. Deferred to the normal change tracker.",
                exception?.HResult);
        }
    }
}
