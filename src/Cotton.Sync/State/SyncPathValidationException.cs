// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.State
{
    /// <summary>
    /// Represents a relative sync path that cannot be synchronized safely across supported platforms.
    /// </summary>
    public class SyncPathValidationException(string relativePath, string? segment, string reason) : ArgumentException($"Relative path '{relativePath}' is not portable: {reason}", nameof(relativePath))
    {
        /// <summary>
        /// Gets the original relative path.
        /// </summary>
        public string RelativePath { get; } = relativePath;

        /// <summary>
        /// Gets the invalid path segment when validation failed on a segment.
        /// </summary>
        public string? Segment { get; } = segment;

        /// <summary>
        /// Gets the validation reason.
        /// </summary>
        public string Reason { get; } = reason;
    }
}
