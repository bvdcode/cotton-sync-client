using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cotton.Sync.State
{
    public partial class SqliteSyncStateStore
    {
        private const int RemovalBatchSize = 500;

        /// <inheritdoc />
        public async Task ReplacePathsAsync(
            string syncPairId,
            IReadOnlyCollection<string> sourcePaths,
            IReadOnlyCollection<SyncStateEntry> replacements,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(syncPairId);
            ArgumentNullException.ThrowIfNull(sourcePaths);
            ArgumentNullException.ThrowIfNull(replacements);

            Dictionary<string, SyncStateEntry> replacementsByKey = NormalizeReplacements(syncPairId, replacements);
            HashSet<string> affectedKeys = BuildAffectedKeys(sourcePaths, replacementsByKey.Keys);
            if (affectedKeys.Count == 0)
            {
                return;
            }

            await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            SemaphoreSlim gate = GetWriteGate();
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await using SyncStateDbContext context = _contextFactory.Create();
                await using IDbContextTransaction transaction = await context.Database
                    .BeginTransactionAsync(cancellationToken)
                    .ConfigureAwait(false);
                foreach (string[] keyBatch in affectedKeys.Chunk(RemovalBatchSize))
                {
                    await RemoveEntriesAsync(
                        context,
                        entry => entry.SyncPairId == syncPairId && keyBatch.Contains(entry.RelativePathKey),
                        cancellationToken).ConfigureAwait(false);
                }

                foreach ((string key, SyncStateEntry replacement) in replacementsByKey)
                {
                    SyncStateEntity entity = new SyncStateEntity(Guid.CreateVersion7())
                    {
                        SyncPairId = syncPairId,
                        RelativePathKey = key,
                    };
                    SyncStateEntityMapper.Update(entity, replacement, key);
                    context.SyncEntries.Add(entity);
                }

                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                _pendingConversions.RemoveSaved(replacementsByKey.Values);
            }
            finally
            {
                _pendingConversions.AddCandidates(replacementsByKey.Values);
                gate.Release();
            }
        }

        private static async Task RemoveEntriesAsync(
            SyncStateDbContext context,
            Expression<Func<SyncStateEntity, bool>> predicate,
            CancellationToken cancellationToken)
        {
            List<Guid> batch;
            do
            {
                batch = await context.SyncEntries
                    .Where(predicate)
                    .OrderBy(entry => entry.RelativePathKey)
                    .Take(RemovalBatchSize)
                    .Select(entry => entry.Id)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                context.SyncEntries.RemoveRange(batch.Select(id => new SyncStateEntity(id)));
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                context.ChangeTracker.Clear();
            }
            while (batch.Count == RemovalBatchSize);
        }

        private static Dictionary<string, SyncStateEntry> NormalizeReplacements(
            string syncPairId,
            IReadOnlyCollection<SyncStateEntry> replacements)
        {
            Dictionary<string, SyncStateEntry> replacementsByKey = new(StringComparer.OrdinalIgnoreCase);
            foreach (SyncStateEntry replacement in replacements)
            {
                ArgumentNullException.ThrowIfNull(replacement);
                string originalPath = replacement.RelativePath;
                string normalizedPath = SyncPath.Normalize(originalPath);
                string key = SyncPath.ToKey(normalizedPath);
                if (replacementsByKey.TryGetValue(key, out SyncStateEntry? existing))
                {
                    throw new SyncPathCollisionException(existing.RelativePath, normalizedPath);
                }

                replacement.SyncPairId = syncPairId;
                replacement.RelativePath = normalizedPath;
                replacementsByKey.Add(key, replacement);
            }

            return replacementsByKey;
        }

        private static HashSet<string> BuildAffectedKeys(
            IReadOnlyCollection<string> sourcePaths,
            IEnumerable<string> replacementKeys)
        {
            HashSet<string> affectedKeys = new(StringComparer.OrdinalIgnoreCase);
            foreach (string sourcePath in sourcePaths)
            {
                affectedKeys.Add(SyncPath.ToKey(sourcePath));
            }

            foreach (string replacementKey in replacementKeys)
            {
                affectedKeys.Add(replacementKey);
            }

            return affectedKeys;
        }
    }
}
