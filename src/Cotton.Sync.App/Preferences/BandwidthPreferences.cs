// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.Preferences
{
    /// <summary>Per-direction limits in decimal megabits per second, shared across all sync pairs.</summary>
    public record BandwidthPreferences
    {
        /// <summary>Minimum selectable manual rate in Mbps.</summary>
        public const int MinimumMbps = 1;

        /// <summary>Maximum selectable manual rate in Mbps.</summary>
        public const int MaximumMbps = 10000;

        /// <summary>Default settings for an installation without stored limits.</summary>
        public static BandwidthPreferences Default { get; } = new(BandwidthMode.Adaptive, 100, 20);

        /// <summary>Creates a validated set of desktop transfer preferences.</summary>
        public BandwidthPreferences(BandwidthMode mode, int downloadMbps, int uploadMbps)
        {
            if (!Enum.IsDefined(mode))
            {
                throw new ArgumentOutOfRangeException(nameof(mode));
            }

            ValidateLimit(downloadMbps, nameof(downloadMbps));
            ValidateLimit(uploadMbps, nameof(uploadMbps));
            Mode = mode;
            DownloadMbps = downloadMbps;
            UploadMbps = uploadMbps;
        }

        /// <summary>Gets the active rate policy.</summary>
        public BandwidthMode Mode { get; }

        /// <summary>Gets the manual download limit in Mbps.</summary>
        public int DownloadMbps { get; }

        /// <summary>Gets the manual upload limit in Mbps.</summary>
        public int UploadMbps { get; }

        private static void ValidateLimit(int value, string name)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinimumMbps, name);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaximumMbps, name);
        }
    }
}
