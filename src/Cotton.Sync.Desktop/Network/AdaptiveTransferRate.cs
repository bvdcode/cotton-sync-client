// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Network
{
    internal class AdaptiveTransferRate
    {
        private const double MinimumRate = 32 * 1024;
        private const double MaximumRate = 1024d * 1024 * 1024;
        private const double SaturationThreshold = 0.96;
        private const double StartupFactor = 1.5;
        private const double ProbeFactor = 1.35;
        private const double RecoveryFactor = 1.06;
        private const double CapacityShare = 0.60;
        private static readonly TimeSpan SamplePeriod = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan DrainPeriod = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan CruisePeriod = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan IdlePeriod = TimeSpan.FromSeconds(3);
        private readonly double _initialRate;
        private TimeSpan _activeTime;
        private TimeSpan _lastData;
        private TimeSpan _nextIncrease;
        private TimeSpan _lastBackoff;
        private long _bytes;
        private double _baseLatencyMs = double.PositiveInfinity;
        private double _probeBase;
        private double _lastDeliveredRate;
        private double _recoveryLimit;
        private int _slowResponses;

        public AdaptiveTransferRate(double initialRate)
        {
            _initialRate = initialRate;
            BytesPerSecond = initialRate;
        }

        public double BytesPerSecond { get; private set; }

        public void RecordTransfer(TimeSpan started, TimeSpan now, int bytes)
        {
            if (started - _lastData >= IdlePeriod)
            {
                BytesPerSecond = _initialRate;
                _baseLatencyMs = double.PositiveInfinity;
                _slowResponses = 0;
                _nextIncrease = now;
                _lastBackoff = TimeSpan.Zero;
                _lastDeliveredRate = 0;
                _recoveryLimit = 0;
                _probeBase = 0;
                _bytes = 0;
                _activeTime = TimeSpan.Zero;
            }

            // Count overlapping transfers once and exclude gaps between files.
            _activeTime += now - (started > _lastData ? started : _lastData);
            _lastData = now;
            _bytes += bytes;
            if (_activeTime < SamplePeriod)
            {
                return;
            }

            double observed = _bytes / _activeTime.TotalSeconds;
            _bytes = 0;
            _activeTime = TimeSpan.Zero;
            AdjustRate(now, observed);
        }

        private void AdjustRate(TimeSpan now, double observed)
        {
            if (observed < BytesPerSecond * SaturationThreshold)
            {
                // Let outstanding writes drain before interpreting a short sample as another slowdown.
                if (_lastBackoff == TimeSpan.Zero || now - _lastBackoff >= DrainPeriod)
                {
                    double floor = BytesPerSecond / 3;
                    // After a stall, probe only up to a share of the last sustained payload rate.
                    double limit = observed < floor ? _lastDeliveredRate * CapacityShare : 0;
                    BackOff(now, Math.Max(observed, floor), limit);
                }
            }
            else
            {
                _lastDeliveredRate = Math.Min(observed, BytesPerSecond);
                Probe(now);
            }
        }

        private void Probe(TimeSpan now)
        {
            if (_probeBase > 0)
            {
                BytesPerSecond = Math.Min(MaximumRate, _probeBase * RecoveryFactor);
                _probeBase = 0;
                _nextIncrease = now + CruisePeriod;
            }
            else if (now >= _nextIncrease)
            {
                if (BytesPerSecond < _recoveryLimit)
                {
                    BytesPerSecond = Math.Min(_recoveryLimit, BytesPerSecond * ProbeFactor);
                    _nextIncrease = now + DrainPeriod;
                    return;
                }

                if (_lastBackoff != TimeSpan.Zero)
                {
                    _probeBase = BytesPerSecond;
                }

                double factor = _probeBase > 0 ? ProbeFactor : StartupFactor;
                BytesPerSecond = Math.Min(MaximumRate, BytesPerSecond * factor);
            }
        }

        public void RecordUploadResponse(TimeSpan started, TimeSpan lastWrite, TimeSpan now, long bytes)
        {
            TimeSpan duration = now - started;
            if (started < _lastBackoff || bytes <= 0 || duration < SamplePeriod)
            {
                return;
            }

            // The socket may accept an entire chunk before the link can deliver it.
            _lastData = now;
            double observed = bytes / duration.TotalSeconds;
            TimeSpan responseDelay = now - lastWrite;
            if (responseDelay.TotalMilliseconds >= 150 && responseDelay >= duration * 0.15
                && observed < BytesPerSecond * SaturationThreshold)
            {
                BackOff(now, observed);
            }
        }

        public void RecordLatency(TimeSpan now, TimeSpan elapsed)
        {
            double milliseconds = elapsed.TotalMilliseconds;
            _baseLatencyMs = Math.Min(_baseLatencyMs * 1.01, milliseconds);
            double tolerance = Math.Max(40, _baseLatencyMs * 0.75);
            _slowResponses = milliseconds > _baseLatencyMs + tolerance ? _slowResponses + 1 : 0;
            if (_slowResponses >= 2 && now - _lastData < IdlePeriod && now - _lastBackoff >= SamplePeriod)
            {
                BackOff(now, BytesPerSecond);
            }
        }

        private void BackOff(TimeSpan now, double observed, double recoveryLimit = 0)
        {
            BytesPerSecond = Math.Max(MinimumRate, observed * CapacityShare);
            _probeBase = 0;
            _slowResponses = 0;
            _lastDeliveredRate = 0;
            _recoveryLimit = recoveryLimit;
            _lastBackoff = now;
            _nextIncrease = now + CruisePeriod;
            _activeTime = TimeSpan.Zero;
            _bytes = 0;
        }
    }
}
