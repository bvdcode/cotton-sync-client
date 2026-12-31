// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.App.SyncApplication
{
    internal class LocalRootAvailabilityTracker
    {
        private readonly Lock _gate = new();
        private readonly HashSet<string> _availableRoots = new(StringComparer.Ordinal);
        private readonly HashSet<string> _missingRoots = new(StringComparer.Ordinal);

        public void Track(IEnumerable<SyncPairSettings> syncPairs)
        {
            lock (_gate)
            {
                _availableRoots.Clear();
                _missingRoots.Clear();
                foreach (SyncPairSettings syncPair in syncPairs.Where(static pair => pair.IsEnabled))
                {
                    _availableRoots.Add(syncPair.LocalRootPath);
                }

                MoveMissingRoots();
            }
        }

        public bool HasRestoredRoot()
        {
            lock (_gate)
            {
                MoveMissingRoots();
                return _missingRoots.Any(Directory.Exists);
            }
        }

        private void MoveMissingRoots()
        {
            foreach (string root in _availableRoots.Where(static root => !Directory.Exists(root)).ToArray())
            {
                _availableRoots.Remove(root);
                _missingRoots.Add(root);
            }
        }
    }
}
