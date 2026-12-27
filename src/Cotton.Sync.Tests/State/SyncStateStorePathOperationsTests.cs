using Cotton.Sync.State;

namespace Cotton.Sync.Tests.State
{
    public class SyncStateStorePathOperationsTests
    {
        [Test]
        public async Task ReplaceEntryAsync_PreservesUnrelatedPairEntries()
        {
            string temporaryDirectory = Path.Combine(
                Path.GetTempPath(),
                "cotton-sync-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaryDirectory);
            string databasePath = Path.Combine(temporaryDirectory, "sync-state.sqlite");
            try
            {
                SqliteSyncStateStore store = new(databasePath);
                await store.InitializeAsync();
                await store.UpsertAsync(new SyncStateEntry
                {
                    SyncPairId = "pair-a",
                    RelativePath = "Library/source.txt",
                    Kind = SyncEntryKind.File,
                    LocalContentHash = "source",
                });
                await store.UpsertAsync(new SyncStateEntry
                {
                    SyncPairId = "pair-a",
                    RelativePath = "Library/keep.txt",
                    Kind = SyncEntryKind.File,
                    LocalContentHash = "keep",
                });
                await store.UpsertAsync(new SyncStateEntry
                {
                    SyncPairId = "pair-b",
                    RelativePath = "Library/other.txt",
                    Kind = SyncEntryKind.File,
                    LocalContentHash = "other",
                });

                await SyncStateStorePathOperations.ReplaceEntryAsync(
                    store,
                    "pair-a",
                    "library/source.TXT",
                    new SyncStateEntry
                    {
                        RelativePath = "Archive/source.txt",
                        Kind = SyncEntryKind.File,
                        LocalContentHash = "source",
                    },
                    CancellationToken.None);

                IReadOnlyList<SyncStateEntry> pairA = await store.LoadPairAsync("pair-a");
                IReadOnlyList<SyncStateEntry> pairB = await store.LoadPairAsync("pair-b");
                Assert.Multiple(() =>
                {
                    Assert.That(pairA.Select(entry => entry.RelativePath), Is.EquivalentTo(new[]
                    {
                        "Archive/source.txt",
                        "Library/keep.txt",
                    }));
                    Assert.That(pairA.Single(entry => entry.RelativePath == "Library/keep.txt").LocalContentHash, Is.EqualTo("keep"));
                    Assert.That(pairB.Select(entry => entry.RelativePath), Is.EqualTo(new[] { "Library/other.txt" }));
                });
            }
            finally
            {
                if (Directory.Exists(temporaryDirectory))
                {
                    Directory.Delete(temporaryDirectory, recursive: true);
                }
            }
        }

        [Test]
        public async Task ReplaceEntryAsync_UsesPathScopedWritesWithoutLoadingPair()
        {
            ScopedStateStore store = new(
            [
                Entry("Library/source.txt", "source"),
                Entry("Library/keep.txt", "keep"),
                Entry("Archive/source.txt", "old-target"),
            ]);

            await SyncStateStorePathOperations.ReplaceEntryAsync(
                store,
                "pair-a",
                "Library/source.txt",
                Entry("Archive/source.txt", "source"),
                CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(store.LoadPairCalls, Is.Zero);
                Assert.That(store.LoadPairEntriesCalls, Is.Zero);
                Assert.That(store.Entries.Select(entry => entry.RelativePath), Is.EquivalentTo(new[]
                {
                    "Archive/source.txt",
                    "Library/keep.txt",
                }));
                Assert.That(store.Entries.Single(entry => entry.RelativePath == "Archive/source.txt").LocalContentHash,
                    Is.EqualTo("source"));
            });
        }

        [Test]
        public async Task ReplacePathsAsync_RejectsCaseInsensitiveDuplicateReplacements()
        {
            string temporaryDirectory = Path.Combine(
                Path.GetTempPath(),
                "cotton-sync-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaryDirectory);
            string databasePath = Path.Combine(temporaryDirectory, "sync-state.sqlite");
            try
            {
                SqliteSyncStateStore store = new(databasePath);
                await store.InitializeAsync();

                SyncPathCollisionException? exception = Assert.ThrowsAsync<SyncPathCollisionException>(() =>
                    store.ReplacePathsAsync(
                        "pair-a",
                        ["Library/source.txt"],
                        [
                            Entry("Archive/Report.txt", "first"),
                            Entry("archive/report.TXT", "second"),
                        ],
                        CancellationToken.None));

                Assert.Multiple(() =>
                {
                    Assert.That(exception, Is.Not.Null);
                    Assert.That(exception!.FirstPath, Is.EqualTo("Archive/Report.txt"));
                    Assert.That(exception.SecondPath, Is.EqualTo("archive/report.TXT"));
                });
            }
            finally
            {
                if (Directory.Exists(temporaryDirectory))
                {
                    Directory.Delete(temporaryDirectory, recursive: true);
                }
            }
        }

        private static SyncStateEntry Entry(string path, string hash)
        {
            return new SyncStateEntry
            {
                SyncPairId = "pair-a",
                RelativePath = path,
                Kind = SyncEntryKind.File,
                LocalContentHash = hash,
            };
        }

        private class ScopedStateStore : ISyncStateStore
        {
            private readonly Dictionary<string, SyncStateEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

            public ScopedStateStore(IEnumerable<SyncStateEntry> entries)
            {
                foreach (SyncStateEntry entry in entries)
                {
                    _entries[SyncPath.ToKey(entry.RelativePath)] = entry;
                }
            }

            public int LoadPairCalls { get; private set; }

            public int LoadPairEntriesCalls { get; private set; }

            public IReadOnlyList<SyncStateEntry> Entries => _entries.Values.ToArray();

            public Task InitializeAsync(CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task<IReadOnlyList<SyncStateEntry>> LoadPairAsync(
                string syncPairId,
                CancellationToken cancellationToken = default)
            {
                LoadPairCalls++;
                throw new InvalidOperationException("Path-scoped replacement must not load the pair.");
            }

            public IAsyncEnumerable<SyncStateEntry> LoadPairEntriesAsync(
                string syncPairId,
                CancellationToken cancellationToken = default)
            {
                LoadPairEntriesCalls++;
                throw new InvalidOperationException("Path-scoped replacement must not stream the pair.");
            }

            public Task<DateTime?> GetPairLastSyncedAtUtcAsync(
                string syncPairId,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult<DateTime?>(null);
            }

            public Task<SyncChangeCursor> GetChangeCursorAsync(
                string syncPairId,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(new SyncChangeCursor { SyncPairId = syncPairId });
            }

            public Task<SyncStateEntry?> GetAsync(
                string syncPairId,
                string relativePath,
                CancellationToken cancellationToken = default)
            {
                _entries.TryGetValue(SyncPath.ToKey(relativePath), out SyncStateEntry? entry);
                return Task.FromResult(entry);
            }

            public Task UpsertAsync(SyncStateEntry entry, CancellationToken cancellationToken = default)
            {
                _entries[SyncPath.ToKey(entry.RelativePath)] = entry;
                return Task.CompletedTask;
            }

            public async Task ReplacePathsAsync(
                string syncPairId,
                IReadOnlyCollection<string> sourcePaths,
                IReadOnlyCollection<SyncStateEntry> replacements,
                CancellationToken cancellationToken = default)
            {
                HashSet<string> affectedKeys = sourcePaths
                    .Select(SyncPath.ToKey)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (SyncStateEntry replacement in replacements)
                {
                    affectedKeys.Add(SyncPath.ToKey(replacement.RelativePath));
                }

                foreach (string key in affectedKeys)
                {
                    _entries.Remove(key);
                }

                foreach (SyncStateEntry replacement in replacements)
                {
                    replacement.SyncPairId = syncPairId;
                    await UpsertAsync(replacement, cancellationToken).ConfigureAwait(false);
                }
            }

            public Task SaveChangeCursorAsync(SyncChangeCursor cursor, CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task DeleteAsync(
                string syncPairId,
                string relativePath,
                CancellationToken cancellationToken = default)
            {
                _entries.Remove(SyncPath.ToKey(relativePath));
                return Task.CompletedTask;
            }

            public Task DeleteByPathPrefixAsync(
                string syncPairId,
                string relativePathPrefix,
                CancellationToken cancellationToken = default)
            {
                throw new NotSupportedException();
            }

            public Task DeletePairAsync(string syncPairId, CancellationToken cancellationToken = default)
            {
                _entries.Clear();
                return Task.CompletedTask;
            }

            public Task ReplacePairAsync(
                string syncPairId,
                IReadOnlyCollection<SyncStateEntry> entries,
                CancellationToken cancellationToken = default)
            {
                throw new InvalidOperationException("Path-scoped replacement must not replace the pair.");
            }
        }
    }
}
