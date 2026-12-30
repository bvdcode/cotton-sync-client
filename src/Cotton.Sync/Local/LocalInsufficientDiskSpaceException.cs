// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Local
{
    /// <summary>
    /// Represents a planned local download that cannot start because the target drive lacks free space.
    /// </summary>
    public class LocalInsufficientDiskSpaceException(string relativePath, long requiredBytes, long availableBytes) : IOException("Not enough disk space to download '" + relativePath + "'. Free space on this computer and retry sync.")
    {
        /// <summary>
        /// Gets the relative path that cannot be downloaded.
        /// </summary>
        public string RelativePath { get; } = relativePath;

        /// <summary>
        /// Gets the required free bytes for the planned download.
        /// </summary>
        public long RequiredBytes { get; } = requiredBytes;

        /// <summary>
        /// Gets the available free bytes on the target drive when the check ran.
        /// </summary>
        public long AvailableBytes { get; } = availableBytes;
    }
}
