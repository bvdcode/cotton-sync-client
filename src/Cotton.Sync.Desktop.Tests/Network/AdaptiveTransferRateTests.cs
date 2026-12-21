// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Network;

namespace Cotton.Sync.Desktop.Tests.Network
{
    public class AdaptiveTransferRateTests
    {
        private const int MiB = 1024 * 1024;

        [Test]
        public void IsolatedStall_RecoversToAShareOfMeasuredThroughputBeforeProbingAgain()
        {
            AdaptiveTransferRate rate = CreateStalledTransfer();
            Assert.That(rate.BytesPerSecond, Is.EqualTo(1.2 * MiB));
            DeliverSamples(rate, 5, 15);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(1.2 * MiB));
            DeliverSamples(rate, 16, 22);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(2.4 * MiB));
        }

        [Test]
        public void SlowerLinkDuringRecovery_DiscardsPreviousCapacity()
        {
            AdaptiveTransferRate rate = CreateStalledTransfer();
            DeliverSamples(rate, 5, 16);
            rate.RecordTransfer(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(8.5), MiB / 2);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(0.6 * MiB));
            DeliverSamples(rate, 18, 30);
            Assert.That(rate.BytesPerSecond, Is.LessThan(0.7 * MiB));
        }

        [Test]
        public void DelayedAcknowledgement_CancelsStallRecovery()
        {
            AdaptiveTransferRate rate = CreateStalledTransfer();
            rate.RecordUploadResponse(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.5),
                TimeSpan.FromSeconds(3), MiB);
            DeliverSamples(rate, 7, 19);
            Assert.That(rate.BytesPerSecond, Is.LessThan(0.7 * MiB));
        }

        [Test]
        public void NewCongestion_CancelsStallRecovery()
        {
            AdaptiveTransferRate rate = CreateStalledTransfer();
            rate.RecordLatency(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20));
            rate.RecordLatency(TimeSpan.FromSeconds(2.5), TimeSpan.FromMilliseconds(160));
            rate.RecordLatency(TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(140));
            DeliverSamples(rate, 7, 19);
            Assert.That(rate.BytesPerSecond, Is.LessThan(0.8 * MiB));
        }

        private static AdaptiveTransferRate CreateStalledTransfer()
        {
            AdaptiveTransferRate rate = new(4 * MiB);
            rate.RecordTransfer(TimeSpan.Zero, TimeSpan.FromSeconds(0.5), 2 * MiB);
            rate.RecordTransfer(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2), 1024);
            return rate;
        }

        private static void DeliverSamples(AdaptiveTransferRate rate, int first, int last)
        {
            for (int sample = first; sample <= last; sample++)
            {
                rate.RecordTransfer(TimeSpan.FromSeconds((sample - 1) / 2d), TimeSpan.FromSeconds(sample / 2d),
                    (int)(rate.BytesPerSecond / 2));
            }
        }

        [Test]
        public void Recovery_ProbesBrieflyWithoutReturningToFullLinkSpeed()
        {
            AdaptiveTransferRate rate = new(4 * MiB);
            rate.RecordTransfer(TimeSpan.Zero, TimeSpan.FromSeconds(0.5), MiB);
            double reduced = rate.BytesPerSecond;
            for (int sample = 2; sample <= 12; sample++)
            {
                rate.RecordTransfer(TimeSpan.FromSeconds((sample - 1) / 2d), TimeSpan.FromSeconds(sample / 2d),
                    (int)(reduced / 2));
            }

            rate.RecordTransfer(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(6.5), (int)(reduced / 2));
            double probe = rate.BytesPerSecond;
            Assert.That(probe, Is.GreaterThan(reduced).And.LessThan(2 * MiB));
            for (int sample = 14; sample <= 22; sample++)
            {
                rate.RecordTransfer(TimeSpan.FromSeconds((sample - 1) / 2d), TimeSpan.FromSeconds(sample / 2d),
                    (int)(rate.BytesPerSecond / 2));
                Assert.That(rate.BytesPerSecond, Is.LessThan(probe));
            }
        }

        [Test]
        public void SustainedTransfers_ProbeBackOffAndResumeAfterCapacityReturns()
        {
            AdaptiveTransferRate rate = new(2 * MiB);
            rate.RecordTransfer(TimeSpan.Zero, TimeSpan.FromSeconds(0.5), MiB);
            Assert.That(rate.BytesPerSecond, Is.GreaterThan(2 * MiB));

            rate.RecordTransfer(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), MiB / 2);
            double reduced = rate.BytesPerSecond;
            Assert.That(reduced, Is.EqualTo(0.60 * MiB));
            for (int second = 1; second <= 5; second++)
            {
                rate.RecordTransfer(TimeSpan.FromSeconds(second), TimeSpan.FromSeconds(second + 1), (int)reduced);
                Assert.That(rate.BytesPerSecond, Is.EqualTo(reduced));
            }

            rate.RecordTransfer(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(7), (int)reduced);
            Assert.That(rate.BytesPerSecond, Is.GreaterThan(reduced));
        }

        [Test]
        public void ParallelStreams_ExcludeIdleGapsAndCountSharedTimeOnce()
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
        public void Congestion_DelayedWritesDuringBackoffDoNotCompoundTheSameDrop()
        {
            AdaptiveTransferRate rate = new(4 * MiB);
            rate.RecordTransfer(TimeSpan.Zero, TimeSpan.FromSeconds(0.5), MiB);
            rate.RecordTransfer(TimeSpan.Zero, TimeSpan.FromSeconds(1.1), 1024);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(1.2 * MiB));
            rate.RecordTransfer(TimeSpan.FromSeconds(1.1), TimeSpan.FromSeconds(2.2), MiB / 2);
            Assert.That(rate.BytesPerSecond, Is.LessThan(MiB));
        }

        [Test]
        public void UploadResponse_SlowAcknowledgementAccountsForAllBufferedStreamsOnlyOnce()
        {
            AdaptiveTransferRate rate = new(8 * MiB);
            rate.RecordUploadResponse(TimeSpan.Zero, TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(2), 4 * MiB);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(1.2 * MiB));
            rate.RecordUploadResponse(TimeSpan.Zero, TimeSpan.FromSeconds(0.35), TimeSpan.FromSeconds(3), 4 * MiB);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(1.2 * MiB));
            rate.RecordTransfer(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4.5), 3 * MiB / 4);
            Assert.That(rate.BytesPerSecond, Is.EqualTo(1.2 * MiB));
        }

        [Test]
        public void Latency_RespondsToSustainedDelayButIgnoresIsolatedSlowRequest()
        {
            AdaptiveTransferRate rate = new(MiB);
            rate.RecordLatency(TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
            rate.RecordTransfer(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.1), MiB / 10);
            rate.RecordLatency(TimeSpan.FromSeconds(1.2), TimeSpan.FromMilliseconds(180));
            Assert.That(rate.BytesPerSecond, Is.EqualTo(MiB));
            rate.RecordLatency(TimeSpan.FromSeconds(1.3), TimeSpan.FromMilliseconds(160));
            Assert.That(rate.BytesPerSecond, Is.LessThan(MiB));
        }
    }
}
