// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Local
{
    /// <summary>
    /// Thrown when a local folder leaves its scanned location before the sync pass finishes.
    /// </summary>
    public class LocalFolderMovedException(string relativePath)
        : IOException($"Local folder '{relativePath}' moved during sync.")
    {
        /// <summary>
        /// Gets the scanned location of the folder.
        /// </summary>
        public string RelativePath { get; } = relativePath;
    }
}
