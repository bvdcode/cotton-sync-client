// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net.Sockets;

namespace Cotton.Sync.Desktop.Network
{
    internal class BandwidthNetworkStream(Socket socket, TransferBandwidth bandwidth, TimeSpan connectTime)
        : NetworkStream(socket, ownsSocket: true)
    {
        private const int MinimumBuffer = 32 * 1024;
        private const int MaximumBuffer = 4 * 1024 * 1024;
        private readonly double _windowSeconds = Math.Clamp(connectTime.TotalSeconds * 2, 0.032, 0.25);
        private int _receiveBuffer;
        private int _sendBuffer;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int streams = Math.Max(1, bandwidth.ActiveDownloads);
            int minimum = Math.Max(MinimumBuffer, TransferPacer.MaximumBlockSize / streams);
            int size = GetWindow(bandwidth.Download, _receiveBuffer, streams, minimum);
            if (size != _receiveBuffer)
            {
                Socket.ReceiveBufferSize = size;
                _receiveBuffer = size;
            }

            return base.ReadAsync(buffer, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int size = GetWindow(bandwidth.Upload, _sendBuffer, 1, MinimumBuffer);
            if (size != _sendBuffer)
            {
                Socket.SendBufferSize = size;
                _sendBuffer = size;
            }

            return base.WriteAsync(buffer, cancellationToken);
        }

        private int GetWindow(TransferPacer pacer, int current, int streams, int minimum)
        {
            // Large TCP queues can keep the link busy even while application reads are paused.
            double rate = pacer.BytesPerSecond;
            if (double.IsPositiveInfinity(rate) && current == 0)
            {
                return 0;
            }

            return (int)Math.Clamp(rate * _windowSeconds / streams, minimum, MaximumBuffer);
        }
    }
}
