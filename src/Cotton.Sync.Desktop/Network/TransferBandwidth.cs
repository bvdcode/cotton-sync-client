// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Preferences;

namespace Cotton.Sync.Desktop.Network
{
    internal class TransferBandwidth
    {
        private const int MaximumActiveDownloads = 4;
        private readonly SemaphoreSlim _downloadSlots = new(MaximumActiveDownloads, MaximumActiveDownloads);
        private readonly object _gate = new();
        private BandwidthPreferences _preferences = BandwidthPreferences.Default;

        public TransferPacer Download { get; } = new(2 * 1024 * 1024, SyncTransferDirection.Download);

        public TransferPacer Upload { get; } = new(512 * 1024, SyncTransferDirection.Upload);

        public int ActiveDownloads => MaximumActiveDownloads - _downloadSlots.CurrentCount;

        public async ValueTask<SemaphoreSlim?> AcquireDownloadAsync(CancellationToken cancellationToken)
        {
            if (double.IsPositiveInfinity(Download.BytesPerSecond))
            {
                return null;
            }

            await _downloadSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
            return _downloadSlots;
        }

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
