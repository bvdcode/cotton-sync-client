// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.VirtualFiles
{
    /// <summary>
    /// Reads the cloud file identifier of a local placeholder without fetching its contents.
    /// </summary>
    public interface ILocalPlaceholderFileIdReader
    {
        /// <summary>
        /// Returns the identifier only for a placeholder belonging to this sync pair and remote root.
        /// </summary>
        Guid? ReadFileId(SyncPair syncPair, string relativePath);
    }
}
