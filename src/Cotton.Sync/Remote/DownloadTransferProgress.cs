// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Remote
{
    internal class DownloadTransferProgress(
        IProgress<SyncTransferProgress> progress,
        string relativePath,
        long? totalBytes) : IProgress<long>
    {
        private readonly IProgress<SyncTransferProgress> _progress = progress;
        private readonly string _relativePath = relativePath;
        private readonly long? _totalBytes = totalBytes;
        private readonly object _gate = new();
        private long _lastTransferredBytes;

        public long LastTransferredBytes
        {
            get
            {
                lock (_gate)
                {
                    return _lastTransferredBytes;
                }
            }
        }

        public void Report(long transferredBytes)
        {
            lock (_gate)
            {
                long boundedTransferredBytes = _totalBytes.HasValue
                    ? Math.Min(transferredBytes, _totalBytes.Value)
                    : transferredBytes;
                _lastTransferredBytes = Math.Max(_lastTransferredBytes, boundedTransferredBytes);
                _progress.Report(new SyncTransferProgress(
                    SyncTransferDirection.Download,
                    _relativePath,
                    _lastTransferredBytes,
                    _totalBytes));
            }
        }
    }
}
