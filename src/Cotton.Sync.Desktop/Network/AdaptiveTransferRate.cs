// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Network
{
    internal class AdaptiveTransferRate
    {
        private const double MinimumRate = 32 * 1024;
        private const double MaximumRate = 1024d * 1024 * 1024;
        private const double ProbeThreshold = 0.96;
        private const double SlowTransferThreshold = 0.85;
        private const double ProbeFactor = 1.35;
        private const double CapacityShare = 0.60;
        private static readonly TimeSpan SamplePeriod = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan CongestionCooldown = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan IdlePeriod = TimeSpan.FromSeconds(3);
        private readonly double _initialRate;
        private TimeSpan _activeTime;
        private TimeSpan _lastData;
        private TimeSpan _nextAdjustment;
        private long _bytes;
        private double _baseLatencyMs = double.PositiveInfinity;
        private int _slowResponses;
        private bool _waitedForBudget;

        public AdaptiveTransferRate(double initialRate)
        {
            _initialRate = initialRate;
            BytesPerSecond = initialRate;
        }

        public double BytesPerSecond { get; private set; }

        public void RecordTransfer(TimeSpan started, TimeSpan now, int bytes, bool waitedForBudget = false)
        {
            if (started - _lastData >= IdlePeriod)
            {
                BytesPerSecond = _initialRate;
                _baseLatencyMs = double.PositiveInfinity;
                _slowResponses = 0;
                _nextAdjustment = now;
                _bytes = 0;
                _activeTime = TimeSpan.Zero;
                _waitedForBudget = false;
            }

            // Count overlapping transfers once and exclude gaps between files.
            _activeTime += now - (started > _lastData ? started : _lastData);
            _lastData = now;
            _bytes += bytes;
            _waitedForBudget |= waitedForBudget;
            if (_activeTime < SamplePeriod)
            {
                return;
            }

            double observed = _bytes / _activeTime.TotalSeconds;
            bool locallyLimited = _waitedForBudget;
            _bytes = 0;
            _activeTime = TimeSpan.Zero;
            _waitedForBudget = false;
            if (now < _nextAdjustment)
            {
                return;
            }

            // Leave room for timer jitter and short gaps in the locally paced reads.
            if (!locallyLimited && observed < BytesPerSecond * SlowTransferThreshold)
            {
                BackOff(now, Math.Max(BytesPerSecond / 2, observed * CapacityShare));
            }
            else if (observed >= BytesPerSecond * ProbeThreshold)
            {
                BytesPerSecond = Math.Min(MaximumRate, BytesPerSecond * ProbeFactor);
                _nextAdjustment = now + ProbeInterval;
            }
        }

        public void RecordLatency(TimeSpan now, TimeSpan elapsed)
        {
            double milliseconds = elapsed.TotalMilliseconds;
            _baseLatencyMs = Math.Min(_baseLatencyMs * 1.01, milliseconds);
            double tolerance = Math.Max(40, _baseLatencyMs * 0.75);
            _slowResponses = milliseconds > _baseLatencyMs + tolerance ? _slowResponses + 1 : 0;
            if (_slowResponses >= 2 && now - _lastData < IdlePeriod && now >= _nextAdjustment)
            {
                BackOff(now, BytesPerSecond * CapacityShare);
            }
        }

        private void BackOff(TimeSpan now, double rate)
        {
            BytesPerSecond = Math.Max(MinimumRate, rate);
            _slowResponses = 0;
            _nextAdjustment = now + CongestionCooldown;
            _activeTime = TimeSpan.Zero;
            _bytes = 0;
            _waitedForBudget = false;
        }
    }
}
