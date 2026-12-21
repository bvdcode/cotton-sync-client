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
            Guid archiveId = Guid.NewGuid();
            Guid reportId = Guid.NewGuid();
            SqliteSyncStateStore store = new(_databasePath);
            await store.InitializeAsync();
            await store.UpsertManyAsync([
                new() { SyncPairId = "pair-a", RelativePath = parent, Kind = SyncEntryKind.Directory },
                new() { SyncPairId = "pair-a", RelativePath = parent + "/Report.pdf", Kind = SyncEntryKind.File,
                    RemoteFileId = reportId, RemoteNodeId = Guid.NewGuid() },
                new() { SyncPairId = "pair-a", RelativePath = parent + "/Archive", Kind = SyncEntryKind.Directory,
                    RemoteNodeId = archiveId },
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

            List<(string RelativePath, SyncEntryKind Kind, Guid? RemoteId)> identities = [];
            await foreach ((string path, SyncEntryKind kind, Guid? id) in reader.LoadDirectChildIdentitiesAsync(
                               "pair-a", @"docs [q]\КНИГИ_%\"))
            {
                identities.Add((path, kind, id));
            }

            Assert.That(identities, Is.EqualTo(new (string, SyncEntryKind, Guid?)[]
            {
                (parent + "/Archive", SyncEntryKind.Directory, archiveId),
                (parent + "/Report.pdf", SyncEntryKind.File, reportId),
            }));
        }
    }
}
