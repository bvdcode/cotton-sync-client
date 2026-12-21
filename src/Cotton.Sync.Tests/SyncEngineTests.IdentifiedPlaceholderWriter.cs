// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Tests
{
    public partial class SyncEngineTests
    {
        private class IdentifiedPlaceholderWriter(IReadOnlyDictionary<string, Guid> ids)
            : FakeRemoteFilePlaceholderWriter, ILocalPlaceholderFileIdReader
        {
            public Guid? ReadFileId(SyncPair syncPair, string relativePath) =>
                ids.TryGetValue(relativePath, out Guid id) ? id : null;
        }
    }
}
