// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Progress;
using CoreSyncTransferProgress = Cotton.Sync.SyncTransferProgress;

namespace Cotton.Sync.App.Runners
{
    internal class AppTransferProgressReporter(Guid syncPairId, IAppTransferProgressPublisher publisher) : IProgress<CoreSyncTransferProgress>
    {
        private readonly AppTransferProgressEstimator _estimator = new();
        private readonly IAppTransferProgressPublisher _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        private readonly Guid _syncPairId = syncPairId;
        private CoreSyncTransferProgress? _latest;

        public void Report(CoreSyncTransferProgress value)
        {
            ArgumentNullException.ThrowIfNull(value);
            _latest = value;
            AppTransferProgressEstimate estimate = _estimator.AddSample(
                value.Direction,
                value.RelativePath,
                value.TransferredBytes,
                value.TotalBytes,
                value.IsCompleted,
                value.OccurredAtUtc);
            _publisher.Publish(ToAppProgress(_syncPairId, value, estimate));
        }

        public void Complete()
        {
            CoreSyncTransferProgress? latest = _latest;
            if (latest is null || latest.IsCompleted)
            {
                return;
            }

            Report(new CoreSyncTransferProgress(
                latest.Direction,
                latest.RelativePath,
                latest.TransferredBytes,
                latest.TotalBytes,
                isCompleted: true));
        }

        private static AppTransferProgress ToAppProgress(
            Guid syncPairId,
            CoreSyncTransferProgress progress,
            AppTransferProgressEstimate estimate)
        {
            return new AppTransferProgress(
                syncPairId,
                progress.Direction,
                progress.RelativePath,
                progress.TransferredBytes,
                progress.TotalBytes,
                progress.IsCompleted,
                progress.OccurredAtUtc,
                estimate.SpeedBytesPerSecond,
                estimate.EstimatedTimeRemaining);
        }
    }
}
