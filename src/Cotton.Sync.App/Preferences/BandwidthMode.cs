// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.Preferences
{
    /// <summary>Determines how the desktop client shares network capacity.</summary>
    public enum BandwidthMode
    {
        /// <summary>Adjust transfer rates as network conditions change.</summary>
        Adaptive = 0,

        /// <summary>Use the selected upload and download rates.</summary>
        Manual = 1,

        /// <summary>Transfer at the speed of the connection.</summary>
        Unlimited = 2,
    }
}
