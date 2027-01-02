// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Local
{
    /// <summary>
    /// Scans everything inside one local folder, whether or not the folder is a cloud placeholder.
    /// </summary>
    public interface ILocalFolderContentsScanner
    {
        /// <summary>
        /// Returns metadata-only lookups for the contents of a folder, without the folder itself.
        /// </summary>
        Task<LocalTreeLookupSnapshot> ScanFolderContentsAsync(
            string rootPath,
            string relativePath,
            CancellationToken cancellationToken = default);
    }
}
