// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Runtime.CompilerServices;

namespace Cotton.Sync.State
{
    /// <summary>
    /// Persists sync baselines for one or more sync pairs.
    /// </summary>
    public interface ISyncStateStore
    {
        /// <summary>
        /// Initializes durable storage if it has not been created yet.
        /// </summary>
        Task InitializeAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads all entries for a sync pair.
        /// </summary>
        Task<IReadOnlyList<SyncStateEntry>> LoadPairAsync(string syncPairId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Streams all entries for a sync pair.
        /// </summary>
        IAsyncEnumerable<SyncStateEntry> LoadPairEntriesAsync(
            string syncPairId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Streams completed file transfers whose first Cloud Files identity has not been saved.
        /// </summary>
        async IAsyncEnumerable<string> LoadPendingPlaceholderConversionPathsAsync(
            string syncPairId,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (SyncStateEntry entry in LoadPairEntriesAsync(syncPairId, cancellationToken)
                               .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (entry.NeedsPlaceholderConversion)
                {
                    yield return entry.RelativePath;
                }
            }
        }

        /// <summary>
        /// Streams directory entries for a sync pair.
        /// </summary>
        async IAsyncEnumerable<SyncStateEntry> LoadPairDirectoryEntriesAsync(
            string syncPairId,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            await foreach (SyncStateEntry entry in LoadPairEntriesAsync(syncPairId, cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Kind == SyncEntryKind.Directory)
                {
                    yield return entry;
                }
            }
        }

        /// <summary>
        /// Streams directory entries at or below a relative path prefix for a sync pair.
        /// </summary>
        async IAsyncEnumerable<SyncStateEntry> LoadDirectoryEntriesByPathPrefixAsync(
            string syncPairId,
            string relativePathPrefix,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePathPrefix);
            string prefixKey = SyncPath.ToKey(relativePathPrefix);
            string childPrefix = prefixKey + "/";
            await foreach (SyncStateEntry entry in LoadPairDirectoryEntriesAsync(syncPairId, cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string entryKey = SyncPath.ToKey(entry.RelativePath);
                if (string.Equals(entryKey, prefixKey, StringComparison.OrdinalIgnoreCase)
                    || entryKey.StartsWith(childPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    yield return entry;
                }
            }
        }

        /// <summary>
        /// Streams file and directory entries at or below a relative path prefix for a sync pair.
        /// </summary>
        async IAsyncEnumerable<SyncStateEntry> LoadEntriesByPathPrefixAsync(
            string syncPairId,
            string relativePathPrefix,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePathPrefix);
            string prefixKey = SyncPath.ToKey(relativePathPrefix);
            string childPrefix = prefixKey + "/";
            await foreach (SyncStateEntry entry in LoadPairEntriesAsync(syncPairId, cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string entryKey = SyncPath.ToKey(entry.RelativePath);
                if (string.Equals(entryKey, prefixKey, StringComparison.OrdinalIgnoreCase)
                    || entryKey.StartsWith(childPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    yield return entry;
                }
            }
        }

        /// <summary>
        /// Streams the display paths and kinds of a directory's immediate children.
        /// </summary>
        async IAsyncEnumerable<(string RelativePath, SyncEntryKind Kind)> LoadDirectChildrenAsync(
            string syncPairId,
            string relativePath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach ((string path, SyncEntryKind kind, _) in LoadDirectChildIdentitiesAsync(
                               syncPairId, relativePath, cancellationToken).ConfigureAwait(false))
            {
                yield return (path, kind);
            }
        }

        /// <summary>
        /// Streams the tracked remote identifiers of a directory's immediate children.
        /// </summary>
        async IAsyncEnumerable<(string RelativePath, SyncEntryKind Kind, Guid? RemoteId)> LoadDirectChildIdentitiesAsync(
            string syncPairId,
            string relativePath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            string parentKey = SyncPath.ToKey(relativePath);
            await foreach (SyncStateEntry entry in LoadEntriesByPathPrefixAsync(syncPairId, relativePath, cancellationToken)
                               .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string key = SyncPath.ToKey(entry.RelativePath);
                if (key.LastIndexOf('/') == parentKey.Length && key.StartsWith(parentKey, StringComparison.Ordinal))
                {
                    yield return (entry.RelativePath, entry.Kind, entry.Kind switch
                    {
                        SyncEntryKind.Directory => entry.RemoteNodeId,
                        SyncEntryKind.File => entry.RemoteFileId,
                        _ => throw new InvalidOperationException($"Unsupported sync entry kind: {entry.Kind}."),
                    });
                }
            }
        }

        /// <summary>
        /// Streams directory entries matching remote folder identifiers and file entries matching remote file identifiers.
        /// </summary>
        async IAsyncEnumerable<SyncStateEntry> LoadEntriesByRemoteIdsAsync(
            string syncPairId,
            IEnumerable<Guid> remoteNodeIds,
            IEnumerable<Guid> remoteFileIds,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            ArgumentNullException.ThrowIfNull(remoteNodeIds);
            ArgumentNullException.ThrowIfNull(remoteFileIds);
            HashSet<Guid> nodeIds = remoteNodeIds
                .Where(static id => id != Guid.Empty)
                .ToHashSet();
            HashSet<Guid> fileIds = remoteFileIds
                .Where(static id => id != Guid.Empty)
                .ToHashSet();
            if (nodeIds.Count == 0 && fileIds.Count == 0)
            {
                yield break;
            }

            await foreach (SyncStateEntry entry in LoadPairEntriesAsync(syncPairId, cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((entry.Kind == SyncEntryKind.Directory
                        && entry.RemoteNodeId.HasValue
                        && nodeIds.Contains(entry.RemoteNodeId.Value))
                    || (entry.Kind == SyncEntryKind.File
                        && entry.RemoteFileId.HasValue
                        && fileIds.Contains(entry.RemoteFileId.Value)))
                {
                    yield return entry;
                }
            }
        }

        /// <summary>
        /// Streams entries for the specified relative path keys.
        /// </summary>
        async IAsyncEnumerable<SyncStateEntry> LoadEntriesByPathKeysAsync(
            string syncPairId,
            IEnumerable<string> relativePathKeys,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            ArgumentNullException.ThrowIfNull(relativePathKeys);
            foreach (string key in relativePathKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(key) || SyncPathIgnoreRules.ShouldIgnore(key))
                {
                    continue;
                }

                SyncStateEntry? entry = await GetAsync(syncPairId, key, cancellationToken).ConfigureAwait(false);
                if (entry is not null)
                {
                    yield return entry;
                }
            }
        }

        /// <summary>
        /// Loads the latest sync timestamp for a sync pair without materializing all entries.
        /// </summary>
        Task<DateTime?> GetPairLastSyncedAtUtcAsync(string syncPairId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads the remote change-feed checkpoint for a sync pair.
        /// </summary>
        Task<SyncChangeCursor> GetChangeCursorAsync(string syncPairId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads one entry by relative path.
        /// </summary>
        Task<SyncStateEntry?> GetAsync(string syncPairId, string relativePath, CancellationToken cancellationToken = default);

        /// <summary>
        /// Inserts or updates one sync entry.
        /// </summary>
        Task UpsertAsync(SyncStateEntry entry, CancellationToken cancellationToken = default);

        /// <summary>
        /// Inserts or updates several sync entries as one durable write batch when supported.
        /// </summary>
        async Task UpsertManyAsync(
            IReadOnlyCollection<SyncStateEntry> entries,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(entries);
            foreach (SyncStateEntry entry in entries)
            {
                await UpsertAsync(entry, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Replaces the entries at the specified paths without loading unrelated pair state.
        /// </summary>
        Task ReplacePathsAsync(
            string syncPairId,
            IReadOnlyCollection<string> sourcePaths,
            IReadOnlyCollection<SyncStateEntry> replacements,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Inserts or updates the remote change-feed checkpoint for a sync pair.
        /// </summary>
        Task SaveChangeCursorAsync(SyncChangeCursor cursor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes one sync entry by relative path.
        /// </summary>
        Task DeleteAsync(string syncPairId, string relativePath, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes the entry at a relative path and all its descendants in one durable write.
        /// </summary>
        Task DeleteByPathPrefixAsync(string syncPairId, string relativePathPrefix, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes all persisted state for a sync pair.
        /// </summary>
        Task DeletePairAsync(string syncPairId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Replaces every entry for a sync pair with a new snapshot.
        /// </summary>
        Task ReplacePairAsync(string syncPairId, IReadOnlyCollection<SyncStateEntry> entries, CancellationToken cancellationToken = default);
    }
}
