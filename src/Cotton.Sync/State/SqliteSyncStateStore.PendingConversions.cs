// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Cotton.Sync.State
{
    public partial class SqliteSyncStateStore
    {
        private const int PendingConversionKeyBatchSize = 500;
        private static readonly ConcurrentDictionary<string, PendingPlaceholderConversionTracker> PendingConversionTrackers =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly PendingPlaceholderConversionTracker _pendingConversions;

        /// <inheritdoc />
        public async IAsyncEnumerable<string> LoadPendingPlaceholderConversionPathsAsync(
            string syncPairId,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            if (_pendingConversions.TryGetCandidates(syncPairId, out string[] candidateKeys))
            {
                foreach (string[] keys in candidateKeys
                             .Order(StringComparer.Ordinal)
                             .Chunk(PendingConversionKeyBatchSize))
                {
                    await foreach (string path in _reader
                                       .LoadPendingPlaceholderConversionPathsAsync(syncPairId, keys, cancellationToken)
                                       .ConfigureAwait(false))
                    {
                        yield return path;
                    }
                }

                yield break;
            }

            _pendingConversions.BeginSearch(syncPairId);
            List<string> pendingPaths = [];
            await foreach (string path in _reader
                               .LoadPendingPlaceholderConversionPathsAsync(syncPairId, relativePathKeys: null, cancellationToken)
                               .ConfigureAwait(false))
            {
                pendingPaths.Add(path);
                yield return path;
            }

            _pendingConversions.CompleteSearch(syncPairId, pendingPaths);
        }
    }
}
