// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.State;

namespace Cotton.Sync.App.Auth
{
    /// <summary>
    /// Describes a server-driven authentication session revocation event.
    /// </summary>
    public class SessionRevocationEvent(DateTime occurredAtUtc)
    {
        /// <summary>
        /// Gets the UTC timestamp when the revocation was handled locally.
        /// </summary>
        public DateTime OccurredAtUtc { get; } = UtcDateTime.Normalize(occurredAtUtc);
    }
}
