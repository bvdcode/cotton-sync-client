// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.LocalChanges
{
    internal class ProviderWriteBurstLease(Action<Guid> endBurst, Guid syncPairId) : IDisposable
    {
        private readonly Action<Guid> _endBurst = endBurst ?? throw new ArgumentNullException(nameof(endBurst));
        private readonly Guid _syncPairId = syncPairId;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _endBurst(_syncPairId);
            }
        }
    }
}
