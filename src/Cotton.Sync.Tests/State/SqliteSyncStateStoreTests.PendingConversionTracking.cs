// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using Microsoft.EntityFrameworkCore;

namespace Cotton.Sync.Tests.State
{
    public partial class SqliteSyncStateStoreTests
    {
        [Test]
        public async Task PendingConversions_AfterFirstSearchFollowEveryKindOfWrite()
        {
            string databasePath = Path.Combine(_tempDirectory, "pending-conversion-writes.db");
            SqliteSyncStateStore store = new(databasePath);
            SqliteSyncStateStore otherStore = new(databasePath);
            await store.UpsertAsync(CreatePendingConversion("first.mp4"));
            Assert.That(await LoadPendingConversionsAsync(store), Is.EqualTo(new[] { "first.mp4" }));

            await otherStore.UpsertAsync(CreatePendingConversion("single.mp4"));
            await store.UpsertManyAsync([CreatePendingConversion("batch.mp4"), CreateFinishedConversion("first.mp4")]);
            Assert.That(await LoadPendingConversionsAsync(store), Is.EqualTo(new[] { "batch.mp4", "single.mp4" }));

            await store.ReplacePathsAsync("pair-a", ["batch.mp4"], [CreatePendingConversion("moved.mp4")]);
            await store.DeleteAsync("pair-a", "single.mp4");
            Assert.That(await LoadPendingConversionsAsync(otherStore), Is.EqualTo(new[] { "moved.mp4" }));

            await store.ReplacePairAsync("pair-a", [CreatePendingConversion("replaced.mp4")]);
            Assert.That(await LoadPendingConversionsAsync(store), Is.EqualTo(new[] { "replaced.mp4" }));

            await store.UpsertAsync(CreateFinishedConversion("replaced.mp4"));
            Assert.That(await LoadPendingConversionsAsync(store), Is.Empty);
        }

        [Test]
        public async Task PendingConversions_KeepFileWhenSavingItsPlaceholderFails()
        {
            string databasePath = Path.Combine(_tempDirectory, "pending-conversion-failure.db");
            SqliteSyncStateStore store = new(databasePath);
            await store.UpsertAsync(CreatePendingConversion("kept.mp4"));
            Assert.That(await LoadPendingConversionsAsync(store), Is.EqualTo(new[] { "kept.mp4" }));

            Assert.ThrowsAsync<DbUpdateException>(async () => await store.ReplacePairAsync(
                "pair-a",
                [CreateFinishedConversion("kept.mp4"), CreateFinishedConversion("KEPT.mp4")]));

            Assert.That(await LoadPendingConversionsAsync(store), Is.EqualTo(new[] { "kept.mp4" }));
        }

        private static async Task<List<string>> LoadPendingConversionsAsync(SqliteSyncStateStore store)
        {
            List<string> paths = [];
            await foreach (string path in store.LoadPendingPlaceholderConversionPathsAsync("pair-a"))
            {
                paths.Add(path);
            }

            return paths;
        }

        private static SyncStateEntry CreatePendingConversion(string path) => new()
        {
            SyncPairId = "pair-a",
            RelativePath = path,
            Kind = SyncEntryKind.File,
            RemoteNodeId = Guid.NewGuid(),
            RemoteFileId = Guid.NewGuid(),
            RemoteFileManifestId = Guid.NewGuid(),
            LocalContentHash = "abcdef",
            RemoteContentHash = "ABCDEF",
            LocalSizeBytes = 123,
            LocalLastWriteUtc = DateTime.UtcNow,
        };

        private static SyncStateEntry CreateFinishedConversion(string path)
        {
            SyncStateEntry entry = CreatePendingConversion(path);
            entry.PlaceholderIdentity = [1, 2, 3];
            return entry;
        }
    }
}
