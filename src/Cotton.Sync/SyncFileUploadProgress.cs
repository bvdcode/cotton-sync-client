// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync
{
    internal class SyncFileUploadProgress : IProgress<SyncTransferProgress>
    {
        private readonly Lock _gate = new();
        private readonly Queue<SyncTransferProgress> _pending = [];
        private bool _isForwarding;
        private IProgress<SyncTransferProgress>? _target;

        public void Report(SyncTransferProgress value)
        {
            lock (_gate)
            {
                if (_isForwarding)
                {
                    _target?.Report(value);
                    return;
                }

                _pending.Enqueue(value);
            }
        }

        public void ForwardTo(IProgress<SyncTransferProgress>? target)
        {
            lock (_gate)
            {
                _target = target;
                _isForwarding = true;
                while (_pending.TryDequeue(out SyncTransferProgress? value))
                {
                    target?.Report(value);
                }
            }
        }
    }
}
