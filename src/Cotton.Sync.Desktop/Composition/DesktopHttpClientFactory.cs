// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Cotton.Sync.Desktop.Network;

namespace Cotton.Sync.Desktop.Composition
{
    internal static class DesktopHttpClientFactory
    {
        private static readonly TimeSpan ConnectFallbackDelay = TimeSpan.FromMilliseconds(250);

        public static HttpClient Create(TimeSpan timeout)
        {
            return Create(timeout, forUpdates: false);
        }

        public static HttpClient CreateForUpdates(TimeSpan timeout)
        {
            return Create(timeout, forUpdates: true);
        }

        private static HttpClient Create(TimeSpan timeout, bool forUpdates)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
            SocketsHttpHandler handler = CreateHandler();
            if (forUpdates)
            {
                handler.AllowAutoRedirect = true;
                handler.UseCookies = false;
            }

            return new HttpClient(handler, disposeHandler: true)
            {
                Timeout = timeout,
            };
        }

        internal static SocketsHttpHandler CreateHandler(TransferBandwidth? bandwidth = null)
        {
            return new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = (context, token) => ConnectAsync(context, bandwidth, token),
            };
        }

        internal static bool HasCustomCertificateValidation()
        {
            using SocketsHttpHandler handler = CreateHandler();
            return handler.SslOptions.RemoteCertificateValidationCallback is not null;
        }

        private static async ValueTask<Stream> ConnectAsync(
            SocketsHttpConnectionContext context,
            TransferBandwidth? bandwidth,
            CancellationToken cancellationToken)
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(
                    context.DnsEndPoint.Host,
                    cancellationToken)
                .ConfigureAwait(false);
            IReadOnlyList<IPAddress> orderedAddresses = OrderAddressesForConnect(addresses);
            Exception? lastException = null;
            List<ConnectAttempt> attempts = new();
            try
            {
                foreach (IPAddress address in orderedAddresses)
                {
                    attempts.Add(StartConnectAttempt(address, context.DnsEndPoint.Port, cancellationToken));
                    ConnectAttempt? attempt = await WaitForCompletedConnectOrFallbackDelayAsync(
                            attempts,
                            ConnectFallbackDelay,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (attempt is not null)
                    {
                        if (attempt.ConnectTask.IsCompletedSuccessfully)
                        {
                            return attempt.CreateStream(bandwidth);
                        }

                        lastException = attempt.ConnectTask.Exception?.GetBaseException();
                        attempt.Dispose();
                    }
                }

                while (attempts.Count > 0)
                {
                    ConnectAttempt completedAttempt = await WaitForCompletedConnectAsync(attempts, cancellationToken)
                        .ConfigureAwait(false);
                    if (completedAttempt.ConnectTask.IsCompletedSuccessfully)
                    {
                        return completedAttempt.CreateStream(bandwidth);
                    }

                    lastException = completedAttempt.ConnectTask.Exception?.GetBaseException();
                    completedAttempt.Dispose();
                }
            }
            finally
            {
                DisposeRemainingAttempts(attempts);
            }

            throw lastException ?? new SocketException((int)SocketError.HostNotFound);
        }

        internal static IReadOnlyList<IPAddress> OrderAddressesForConnect(IEnumerable<IPAddress> addresses)
        {
            ArgumentNullException.ThrowIfNull(addresses);
            return addresses
                .Where(static address => address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                .ToArray();
        }

        private static ConnectAttempt StartConnectAttempt(
            IPAddress address,
            int port,
            CancellationToken cancellationToken)
        {
            Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            return new ConnectAttempt(
                address,
                socket,
                socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken).AsTask());
        }

        private static async Task<ConnectAttempt> WaitForCompletedConnectAsync(
            List<ConnectAttempt> attempts,
            CancellationToken cancellationToken)
        {
            Task[] connectTasks = CreateConnectTaskSnapshot(attempts);
            Task completedTask = await Task.WhenAny(connectTasks)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            return RemoveCompletedAttempt(attempts, completedTask);
        }

        internal static async Task<ConnectAttempt?> WaitForCompletedConnectOrFallbackDelayAsync(
            List<ConnectAttempt> attempts,
            TimeSpan fallbackDelay,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(attempts);
            ArgumentOutOfRangeException.ThrowIfLessThan(fallbackDelay, TimeSpan.Zero);
            Task[] connectTasks = CreateConnectTaskSnapshot(attempts);
            Task<Task> completedConnectTask = Task.WhenAny(connectTasks);
            Task fallbackDelayTask = Task.Delay(fallbackDelay, cancellationToken);
            Task completedTask = await Task.WhenAny(completedConnectTask, fallbackDelayTask).ConfigureAwait(false);
            if (completedTask == fallbackDelayTask)
            {
                await fallbackDelayTask.ConfigureAwait(false);
                return null;
            }

            Task completedConnect = await completedConnectTask.ConfigureAwait(false);
            return RemoveCompletedAttempt(attempts, completedConnect);
        }

        private static ConnectAttempt RemoveCompletedAttempt(List<ConnectAttempt> attempts, Task completedTask)
        {
            ConnectAttempt completedAttempt = attempts.Single(attempt => ReferenceEquals(attempt.ConnectTask, completedTask));
            attempts.Remove(completedAttempt);
            return completedAttempt;
        }

        internal static void DisposeRemainingAttempts(List<ConnectAttempt> attempts)
        {
            ArgumentNullException.ThrowIfNull(attempts);
            ConnectAttempt[] remainingAttempts = attempts.ToArray();
            attempts.Clear();
            foreach (ConnectAttempt attempt in remainingAttempts)
            {
                attempt.Dispose();
            }
        }

        private static Task[] CreateConnectTaskSnapshot(List<ConnectAttempt> attempts)
        {
            return attempts
                .Select(static attempt => attempt.ConnectTask)
                .ToArray();
        }

        internal static async Task ObserveConnectCleanupFailureAsync(Task connectTask)
        {
            ArgumentNullException.ThrowIfNull(connectTask);
            try
            {
                await connectTask.ConfigureAwait(false);
            }
            catch (Exception)
            {
                _ = connectTask.Exception;
            }
        }

        internal class ConnectAttempt : IDisposable
        {
            private readonly long _started = Stopwatch.GetTimestamp();
            private bool _completed;

            public ConnectAttempt(IPAddress address, Socket socket, Task connectTask)
            {
                Address = address;
                Socket = socket;
                ConnectTask = connectTask;
            }

            public IPAddress Address { get; }

            public Socket Socket { get; }

            public Task ConnectTask { get; }

            public Task CleanupTask { get; private set; } = Task.CompletedTask;

            public NetworkStream CreateStream(TransferBandwidth? bandwidth)
            {
                NetworkStream stream = bandwidth is null
                    ? new NetworkStream(Socket, ownsSocket: true)
                    : new BandwidthNetworkStream(Socket, bandwidth, Stopwatch.GetElapsedTime(_started));
                _completed = true;
                return stream;
            }

            public void Dispose()
            {
                if (!_completed)
                {
                    Socket.Dispose();
                    CleanupTask = ObserveConnectCleanupFailureAsync(ConnectTask);
                }
            }
        }
    }
}
