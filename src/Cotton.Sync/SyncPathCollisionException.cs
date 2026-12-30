// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync
{
    /// <summary>
    /// Represents a sync path collision that cannot be reconciled safely on case-insensitive file systems.
    /// </summary>
    public class SyncPathCollisionException(string firstPath, string secondPath) : Exception($"Case-insensitive path collision detected between '{firstPath}' and '{secondPath}'.")
    {
        /// <summary>
        /// Gets the first colliding relative path.
        /// </summary>
        public string FirstPath { get; } = firstPath;

        /// <summary>
        /// Gets the second colliding relative path.
        /// </summary>
        public string SecondPath { get; } = secondPath;
    }
}
