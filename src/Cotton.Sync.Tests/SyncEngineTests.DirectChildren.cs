// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task LoadDirectChildrenAsync_ReturnsOnlyImmediateChildrenOfLiteralPath(bool useStreamingStore)
        {
            const string parent = "Docs [Q]/Книги_%";
            SqliteSyncStateStore store = new(_databasePath);
            await store.InitializeAsync();
            await store.UpsertManyAsync([
                new() { SyncPairId = "pair-a", RelativePath = parent, Kind = SyncEntryKind.Directory },
                new() { SyncPairId = "pair-a", RelativePath = parent + "/Report.pdf", Kind = SyncEntryKind.File },
                new() { SyncPairId = "pair-a", RelativePath = parent + "/Archive", Kind = SyncEntryKind.Directory },
                new() { SyncPairId = "pair-a", RelativePath = parent + "/Archive/old.pdf", Kind = SyncEntryKind.File },
                new() { SyncPairId = "pair-a", RelativePath = parent + "2/file.txt", Kind = SyncEntryKind.File },
                new() { SyncPairId = "pair-a", RelativePath = "Docs Q/Книги_%/file.txt", Kind = SyncEntryKind.File },
                new() { SyncPairId = "pair-a", RelativePath = "Docs [Q]/КнигиXyz/file.txt", Kind = SyncEntryKind.File },
                new() { SyncPairId = "pair-b", RelativePath = parent + "/Other.pdf", Kind = SyncEntryKind.File },
            ]);

            ISyncStateStore reader = useStreamingStore ? new StreamingOnlyStateStore(store) : store;
            List<(string RelativePath, SyncEntryKind Kind)> children = [];
            await foreach ((string path, SyncEntryKind kind) in reader.LoadDirectChildrenAsync("pair-a", @"docs [q]\КНИГИ_%\"))
            {
                children.Add((path, kind));
            }

            Assert.That(children, Is.EqualTo(new[]
            {
                (parent + "/Archive", SyncEntryKind.Directory),
                (parent + "/Report.pdf", SyncEntryKind.File),
            }));
        }
    }
}
