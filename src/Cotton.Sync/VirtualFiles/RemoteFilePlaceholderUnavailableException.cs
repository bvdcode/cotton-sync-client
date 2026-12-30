// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;

namespace Cotton.Sync.VirtualFiles
{
    /// <summary>
    /// Indicates that a virtual-files placeholder cannot be created for a recoverable, user-actionable reason.
    /// </summary>
    public class RemoteFilePlaceholderUnavailableException(string relativePath, string reason) : Exception(CreateMessage(relativePath, reason))
    {
        /// <summary>
        /// Gets the normalized placeholder path.
        /// </summary>
        public string RelativePath { get; } = SyncPath.Normalize(relativePath);

        /// <summary>
        /// Gets the user-actionable reason.
        /// </summary>
        public string Reason { get; } = string.IsNullOrWhiteSpace(reason)
                ? "Virtual-files placeholder creation is unavailable."
                : reason.Trim();

        private static string CreateMessage(string relativePath, string reason)
        {
            string normalizedPath = string.IsNullOrWhiteSpace(relativePath)
                ? "item"
                : SyncPath.Normalize(relativePath);
            string normalizedReason = string.IsNullOrWhiteSpace(reason)
                ? "Virtual-files placeholder creation is unavailable."
                : reason.Trim();
            return normalizedPath + ": " + normalizedReason;
        }
    }
}
