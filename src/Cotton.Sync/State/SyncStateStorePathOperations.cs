namespace Cotton.Sync.State
{
    internal static class SyncStateStorePathOperations
    {
        public static async Task ReplaceEntryAsync(
            ISyncStateStore stateStore,
            string syncPairId,
            string sourcePath,
            SyncStateEntry replacement,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stateStore);
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
            ArgumentNullException.ThrowIfNull(replacement);
            await ReplaceEntriesAsync(
                    stateStore,
                    syncPairId,
                    [sourcePath],
                    [replacement],
                    cancellationToken)
                .ConfigureAwait(false);
        }

        public static async Task ReplaceEntriesAsync(
            ISyncStateStore stateStore,
            string syncPairId,
            IReadOnlyCollection<string> sourcePaths,
            IReadOnlyCollection<SyncStateEntry> replacements,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stateStore);
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            ArgumentNullException.ThrowIfNull(sourcePaths);
            ArgumentNullException.ThrowIfNull(replacements);
            await stateStore.ReplacePathsAsync(
                    syncPairId,
                    sourcePaths,
                    replacements,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
