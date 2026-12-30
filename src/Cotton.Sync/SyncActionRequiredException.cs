// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync
{
    /// <summary>
    /// Represents a sync pass that was blocked by a safety condition requiring user review.
    /// </summary>
    public class SyncActionRequiredException(string message) : Exception(message)
    {
    }
}
