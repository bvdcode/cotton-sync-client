// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.State
{
    /// <summary>
    /// Remembers which files may still need a placeholder so that the complete state is searched only once.
    /// </summary>
    internal class PendingPlaceholderConversionTracker
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, HashSet<string>> _candidateKeysByPair = new(StringComparer.Ordinal);
        private readonly HashSet<string> _searchedPairs = new(StringComparer.Ordinal);

        public bool TryGetCandidates(string syncPairId, out string[] candidateKeys)
        {
            lock (_gate)
            {
                bool isSearched = _searchedPairs.Contains(syncPairId);
                candidateKeys = isSearched ? [.. _candidateKeysByPair[syncPairId]] : [];
                return isSearched;
            }
        }

        public void BeginSearch(string syncPairId)
        {
            lock (_gate)
            {
                _candidateKeysByPair.TryAdd(syncPairId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }
        }

        public void CompleteSearch(string syncPairId, IEnumerable<string> pendingPaths)
        {
            lock (_gate)
            {
                _candidateKeysByPair[syncPairId].UnionWith(pendingPaths.Select(SyncPath.ToKey));
                _searchedPairs.Add(syncPairId);
            }
        }

        public void AddCandidates(IEnumerable<SyncStateEntry> entries)
        {
            lock (_gate)
            {
                foreach (SyncStateEntry entry in entries.Where(IsCandidate))
                {
                    if (_candidateKeysByPair.TryGetValue(entry.SyncPairId, out HashSet<string>? candidateKeys))
                    {
                        candidateKeys.Add(SyncPath.ToKey(entry.RelativePath));
                    }
                }
            }
        }

        public void RemoveSaved(IEnumerable<SyncStateEntry> savedEntries)
        {
            lock (_gate)
            {
                foreach (SyncStateEntry entry in savedEntries.Where(static entry => !IsCandidate(entry)))
                {
                    if (_candidateKeysByPair.TryGetValue(entry.SyncPairId, out HashSet<string>? candidateKeys))
                    {
                        candidateKeys.Remove(SyncPath.ToKey(entry.RelativePath));
                    }
                }
            }
        }

        private static bool IsCandidate(SyncStateEntry entry)
        {
            return entry.Kind == SyncEntryKind.File && entry.PlaceholderIdentity is null;
        }
    }
}
