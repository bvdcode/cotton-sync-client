// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Preferences;
using System.Diagnostics;

namespace Cotton.Sync.Desktop.Network
{
    internal class TransferPacer(double initialRate, SyncTransferDirection direction)
    {
        private const int BytesPerMegabit = 1_000_000 / 8;
        internal const int MaximumBlockSize = 64 * 1024;
        private const double MaximumBurstSeconds = 0.032;
        private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(15);
        private readonly double _initialRate = initialRate;
        private readonly SemaphoreSlim _queue = new(1, 1);
        private readonly object _gate = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private AdaptiveTransferRate? _adaptive = new(initialRate);
        private double _rate = initialRate;
        private double _credit;
        private long _totalBytes;
        private TimeSpan _lastRefill;
        private BandwidthMode _mode = BandwidthMode.Adaptive;
        private TimeSpan _sampleStart;
        private TimeSpan _lastSample;
        private long _sampleBytes;

        internal double BytesPerSecond => Volatile.Read(ref _rate);

        internal TimeSpan Elapsed => _clock.Elapsed;

        public int ReadSize => (int)Math.Clamp(BytesPerSecond * 0.016, 1024, MaximumBlockSize);

        public void Configure(BandwidthMode mode, int limitMbps)
        {
            lock (_gate)
            {
                (_adaptive, _rate) = mode switch
                {
                    BandwidthMode.Adaptive => (new AdaptiveTransferRate(_initialRate), _initialRate),
                    BandwidthMode.Manual => ((AdaptiveTransferRate?)null, limitMbps * (double)BytesPerMegabit),
                    BandwidthMode.Unlimited => (null, double.PositiveInfinity),
                    _ => throw new ArgumentOutOfRangeException(nameof(mode)),
                };
                _mode = mode;
                _sampleBytes = 0;
                _totalBytes = 0;
                _credit = 0;
                _lastRefill = _clock.Elapsed;
            }
        }

        public void RecordPayload(int bytes)
        {
            double measuredMbps;
            double targetMbps;
            BandwidthMode mode;
            lock (_gate)
            {
                TimeSpan now = _clock.Elapsed;
                if (_sampleBytes == 0 || now - _lastSample >= ReportInterval)
                {
                    _sampleStart = now;
                    _sampleBytes = 0;
                }

                _lastSample = now;
                _sampleBytes += bytes;
                TimeSpan duration = now - _sampleStart;
                if (duration < ReportInterval)
                {
                    return;
                }

                mode = _mode;
                measuredMbps = _sampleBytes / duration.TotalSeconds / BytesPerMegabit;
                targetMbps = _rate / BytesPerMegabit;
                _sampleBytes = 0;
            }

            Trace.TraceInformation(
                "Sync bandwidth: direction={0}, mode={1}, averagePayloadMbps={2:F2}, currentTargetMbps={3:F2}.",
                direction, mode, measuredMbps, targetMbps);
        }

        public (TimeSpan Start, long Bytes) StartUpload()
        {
            lock (_gate)
            {
                return (_clock.Elapsed, _totalBytes);
            }
        }

        public void RecordUploadResponse((TimeSpan Start, long Bytes) upload, TimeSpan lastWrite)
        {
            lock (_gate)
            {
                if (_adaptive is not null)
                {
                    _adaptive.RecordUploadResponse(upload.Start, lastWrite, _clock.Elapsed, _totalBytes - upload.Bytes);
                    _rate = _adaptive.BytesPerSecond;
                }
            }
        }

        public void RecordLatency(TimeSpan elapsed)
        {
            lock (_gate)
            {
                if (_adaptive is not null)
                {
                    _adaptive.RecordLatency(_clock.Elapsed, elapsed);
                    _rate = _adaptive.BytesPerSecond;
                }
            }
        }

        public async ValueTask PaceAsync(TimeSpan started, int bytes, CancellationToken cancellationToken)
        {
            if (double.IsPositiveInfinity(BytesPerSecond) || bytes == 0)
            {
                return;
            }

            await _queue.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    double delay;
                    lock (_gate)
                    {
                        if (double.IsPositiveInfinity(_rate))
                        {
                            return;
                        }

                        TimeSpan now = _clock.Elapsed;
                        double elapsed = (now - _lastRefill).TotalSeconds;
                        _lastRefill = now;
                        _credit = Math.Min(Math.Max(bytes, _rate * MaximumBurstSeconds), _credit + (elapsed * _rate));
                        if (_credit >= bytes)
                        {
                            _credit -= bytes;
                            if (_adaptive is not null)
                            {
                                _totalBytes += bytes;
                                _adaptive.RecordTransfer(started, now, bytes);
                                _rate = _adaptive.BytesPerSecond;
                            }

                            return;
                        }

                        delay = Math.Min(MaximumBurstSeconds, (bytes - _credit) / _rate);
                    }

                    await Task.Delay((int)Math.Ceiling(delay * 1000), cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _queue.Release();
            }
        }
    }
}
