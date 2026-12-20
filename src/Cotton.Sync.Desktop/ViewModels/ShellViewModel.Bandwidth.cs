// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Preferences;

namespace Cotton.Sync.Desktop.ViewModels
{
    internal partial class ShellViewModel
    {
        private BandwidthPreferences _bandwidth = BandwidthPreferences.Default;
        private BandwidthPreferences _savedBandwidth = BandwidthPreferences.Default;
        private bool _savingBandwidth;

        public int BandwidthModeIndex
        {
            get => (int)_bandwidth.Mode;
            set
            {
                if (Enum.IsDefined((BandwidthMode)value))
                {
                    ChangeBandwidth(new BandwidthPreferences((BandwidthMode)value, _bandwidth.DownloadMbps, _bandwidth.UploadMbps));
                }
            }
        }

        public bool IsManualBandwidth => _bandwidth.Mode == BandwidthMode.Manual;
        public decimal MinimumBandwidthMbps => BandwidthPreferences.MinimumMbps;
        public decimal MaximumBandwidthMbps => BandwidthPreferences.MaximumMbps;

        public decimal? DownloadLimitMbps
        {
            get => _bandwidth.DownloadMbps;
            set
            {
                if (value is >= BandwidthPreferences.MinimumMbps and <= BandwidthPreferences.MaximumMbps)
                {
                    ChangeBandwidth(new BandwidthPreferences(_bandwidth.Mode, (int)value, _bandwidth.UploadMbps));
                }
            }
        }

        public decimal? UploadLimitMbps
        {
            get => _bandwidth.UploadMbps;
            set
            {
                if (value is >= BandwidthPreferences.MinimumMbps and <= BandwidthPreferences.MaximumMbps)
                {
                    ChangeBandwidth(new BandwidthPreferences(_bandwidth.Mode, _bandwidth.DownloadMbps, (int)value));
                }
            }
        }

        private void LoadBandwidth(BandwidthPreferences preferences)
        {
            _savedBandwidth = preferences;
            _bandwidth = preferences;
            OnPropertyChanged(nameof(BandwidthModeIndex));
            OnPropertyChanged(nameof(IsManualBandwidth));
            OnPropertyChanged(nameof(DownloadLimitMbps));
            OnPropertyChanged(nameof(UploadLimitMbps));
        }

        private void ChangeBandwidth(BandwidthPreferences preferences)
        {
            if (_bandwidth == preferences || _isLoadingSnapshot)
            {
                return;
            }

            _bandwidth = preferences;
            OnPropertyChanged(nameof(IsManualBandwidth));
            if (!_savingBandwidth)
            {
                _ = SaveBandwidthAsync();
            }
        }

        private async Task SaveBandwidthAsync()
        {
            _savingBandwidth = true;
            try
            {
                while (_savedBandwidth != _bandwidth)
                {
                    BandwidthPreferences pending = _bandwidth;
                    await _controller.SetBandwidthAsync(pending).ConfigureAwait(true);
                    _savedBandwidth = pending;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LoadBandwidth(_savedBandwidth);
                HandleCommandError(exception);
            }
            finally
            {
                _savingBandwidth = false;
            }
        }
    }
}
