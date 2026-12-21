// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using System.Net.Sockets;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.Desktop.Network;

namespace Cotton.Sync.Desktop.Tests.Network
{
    public class BandwidthNetworkStreamTests
    {
        [Test]
        public async Task ExistingConnection_AdjustsReceiveAndSendQueuesIndependently()
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            using TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            using Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(listener.LocalEndpoint, timeout.Token);
            using TcpClient peer = await listener.AcceptTcpClientAsync(timeout.Token);
            TransferBandwidth bandwidth = new();
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Unlimited, 1, 1));
            await using BandwidthNetworkStream stream = new(socket, bandwidth, TimeSpan.FromMilliseconds(5));
            int initialReceive = socket.ReceiveBufferSize;
            int initialSend = socket.SendBufferSize;
            await RoundTripAsync(stream, peer.GetStream(), timeout.Token);
            Assert.That(socket.ReceiveBufferSize, Is.EqualTo(initialReceive));
            Assert.That(socket.SendBufferSize, Is.EqualTo(initialSend));

            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 1, 50));
            await RoundTripAsync(stream, peer.GetStream(), timeout.Token);
            int limitedReceive = socket.ReceiveBufferSize;
            int fastSend = socket.SendBufferSize;
            Assert.That(limitedReceive, Is.GreaterThanOrEqualTo(TransferPacer.MaximumBlockSize));
            bandwidth.Apply(new BandwidthPreferences(BandwidthMode.Manual, 50, 1));
            await RoundTripAsync(stream, peer.GetStream(), timeout.Token);
            Assert.That(socket.ReceiveBufferSize, Is.GreaterThan(limitedReceive));
            Assert.That(socket.SendBufferSize, Is.LessThan(fastSend));
        }

        private static async Task RoundTripAsync(Stream client, NetworkStream peer, CancellationToken token)
        {
            byte[] data = [1, 2, 3, 4];
            byte[] received = new byte[data.Length];
            await client.WriteAsync(data.AsMemory(), token);
            await peer.ReadExactlyAsync(received, token);
            await peer.WriteAsync(received, token);
            await client.ReadExactlyAsync(received, token);
            Assert.That(received, Is.EqualTo(data));
        }
    }
}
