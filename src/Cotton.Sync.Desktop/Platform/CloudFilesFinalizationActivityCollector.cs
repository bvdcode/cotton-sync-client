// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Activities;
using Cotton.Sync.State;

namespace Cotton.Sync.Desktop.Platform
{
    internal class CloudFilesFinalizationActivityCollector : IObserver<AppSyncActivity>
    {
        private readonly Guid _syncPairId;
        private readonly object _gate = new();
        private readonly Dictionary<string, SyncActivityKind> _activities = new(StringComparer.OrdinalIgnoreCase);

        public CloudFilesFinalizationActivityCollector(Guid syncPairId)
        {
            _syncPairId = syncPairId;
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(AppSyncActivity value)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.SyncPairId != _syncPairId
                || value.Type is not (SyncActivityKind.Uploaded or SyncActivityKind.Converged
                    or SyncActivityKind.Downloaded or SyncActivityKind.Conflict)
                || string.IsNullOrWhiteSpace(value.ItemPath))
            {
                return;
            }

            string normalizedPath;
            try
            {
                normalizedPath = SyncPath.Normalize(value.ItemPath);
            }
            catch (ArgumentException)
            {
                return;
            }

            lock (_gate)
            {
                _activities[normalizedPath] = value.Type;
            }
        }

        public IReadOnlyList<KeyValuePair<string, SyncActivityKind>> GetActivities()
        {
            lock (_gate)
            {
                return [.. _activities.OrderBy(static activity => activity.Key, StringComparer.OrdinalIgnoreCase)];
            }
        }
    }
}
