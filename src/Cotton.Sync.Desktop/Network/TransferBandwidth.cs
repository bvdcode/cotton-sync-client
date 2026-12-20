// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Preferences;

namespace Cotton.Sync.Desktop.Network
{
    internal class TransferBandwidth
    {
        private readonly object _gate = new();
        private BandwidthPreferences _preferences = BandwidthPreferences.Default;

        public TransferPacer Download { get; } = new(2 * 1024 * 1024);

        public TransferPacer Upload { get; } = new(512 * 1024);

        public void Apply(BandwidthPreferences preferences)
        {
            lock (_gate)
            {
                if (_preferences == preferences)
                {
                    return;
                }

                Download.Configure(preferences.Mode, preferences.DownloadMbps);
                Upload.Configure(preferences.Mode, preferences.UploadMbps);
                _preferences = preferences;
            }
        }
    }
}
