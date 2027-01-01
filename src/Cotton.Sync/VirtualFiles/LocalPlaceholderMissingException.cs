// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.VirtualFiles
{
    /// <summary>
    /// Reports that a placeholder expected at a local path is no longer there.
    /// </summary>
    public class LocalPlaceholderMissingException(string relativePath, Exception innerException)
        : Exception("The local placeholder is no longer at " + relativePath + ".", innerException)
    {
        /// <summary>
        /// Gets the local path where the placeholder was expected.
        /// </summary>
        public string RelativePath { get; } = relativePath;
    }
}
