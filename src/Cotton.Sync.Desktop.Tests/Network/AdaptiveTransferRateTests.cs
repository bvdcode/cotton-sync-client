// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Network;

namespace Cotton.Sync.Desktop.Tests.Network
{
    public class AdaptiveTransferRateTests
    {
        private const int MiB = 1024 * 1024;

        [TestCase(0.92, false)]
        [TestCase(0.70, true)]
        public void NearTargetOrLocallyLimitedDeliveryDoesNotReduceTheRate(double utilization, bool waitedForBudget)
        {
            AdaptiveTransferRate rate = new(2 * MiB);
            for (int sample = 1; sample <= 32; sample++)
            {
                DeliverSample(rate, sample, utilization, waitedForBudget);
            }

            Assert.That(rate.BytesPerSecond, Is.EqualTo(2 * MiB));
        }

        [Test]
        public void IsolatedStallReducesTheRateOnceThenProbesAgain()
        {
            AdaptiveTransferRate rate = new(4 * MiB);
            DeliverSample(rate, 1);
            double previous = rate.BytesPerSecond;
            rate.RecordTransfer(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2), 1024);
            double reduced = rate.BytesPerSecond;
            Assert.That(reduced, Is.EqualTo(previous / 2));

            for (int sample = 5; sample < 16; sample++)
            {
                DeliverSample(rate, sample);
                Assert.That(rate.BytesPerSecond, Is.EqualTo(reduced));
            }

            DeliverSample(rate, 16);
            Assert.That(rate.BytesPerSecond, Is.GreaterThan(reduced).And.LessThan(previous));
        }

        [Test]
        public void SustainedLowDeliveryLowersTheRateAfterEachCooldown()
        {
            AdaptiveTransferRate rate = new(4 * MiB);
            DeliverSample(rate, 1, utilization: 0.1);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(2 * MiB));

            for (int sample = 2; sample < 13; sample++)
            {
                DeliverSample(rate, sample, utilization: 0.1);
            }

            Assert.That(rate.BytesPerSecond, Is.EqualTo(2 * MiB));
            DeliverSample(rate, 13, utilization: 0.1);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(MiB));
        }

        [Test]
        public void ParallelStreamsCountSharedTimeOnceAndResetAfterIdle()
        {
            AdaptiveTransferRate rate = new(MiB);
            for (int second = 0; second < 2; second++)
            {
                rate.RecordTransfer(TimeSpan.FromSeconds(second), TimeSpan.FromSeconds(second + 0.125), MiB / 8);
                rate.RecordTransfer(TimeSpan.FromSeconds(second), TimeSpan.FromSeconds(second + 0.25), MiB / 8);
            }

            Assert.That(rate.BytesPerSecond, Is.GreaterThan(MiB));
            rate.RecordTransfer(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(12.1), MiB / 10);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(MiB));
        }

        [Test]
        public void LatencyRespondsToSustainedDelayButIgnoresAnIsolatedSlowRequest()
        {
            AdaptiveTransferRate rate = new(MiB);
            rate.RecordLatency(TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
            rate.RecordTransfer(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.1), MiB / 10);
            rate.RecordLatency(TimeSpan.FromSeconds(1.2), TimeSpan.FromMilliseconds(180));
            Assert.That(rate.BytesPerSecond, Is.EqualTo(MiB));
            rate.RecordLatency(TimeSpan.FromSeconds(1.3), TimeSpan.FromMilliseconds(160));
            Assert.That(rate.BytesPerSecond, Is.EqualTo(0.6 * MiB));
        }

        private static void DeliverSample(
            AdaptiveTransferRate rate, int sample, double utilization = 1, bool waitedForBudget = false)
        {
            rate.RecordTransfer(TimeSpan.FromSeconds((sample - 1) / 2d), TimeSpan.FromSeconds(sample / 2d),
                (int)(rate.BytesPerSecond * utilization / 2), waitedForBudget);
        }
    }
}
