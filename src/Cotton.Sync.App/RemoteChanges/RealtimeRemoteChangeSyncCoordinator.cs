// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Auth;
using Cotton.Sdk.Realtime;
using Cotton.Sync.App.Supervision;
using Cotton.Sync.App.Runners;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotton.Sync.App.RemoteChanges
{
    /// <summary>
    /// Listens to remote realtime events and requests debounced sync passes.
    /// </summary>
    public partial class RealtimeRemoteChangeSyncCoordinator : IRemoteChangeSyncCoordinator
    {
        private static readonly TimeSpan DefaultDebounceInterval = TimeSpan.FromMilliseconds(750);
        private static readonly TimeSpan DefaultMaxDebounceDelay = TimeSpan.FromSeconds(5);

        private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
        private readonly object _pendingGate = new();
        private readonly TimeSpan _debounceInterval;
        private readonly TimeSpan _maxDebounceDelay;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger<RealtimeRemoteChangeSyncCoordinator> _logger;
        private readonly ICottonRealtimeClient _realtime;
        private readonly ISessionRevocationHandler _sessionRevocationHandler;
        private readonly SyncRequestConnectionRetry _syncRequest;
        private CancellationTokenSource? _lifetime;
        private PendingRemoteSyncRequest? _pendingSync;
        private readonly HashSet<PendingRemoteSyncRequest> _pendingRequests = [];
        private int _sessionRevocationRequested;
        private bool _isSubscribed;

        internal int PendingRequestCount
        {
            get
            {
                lock (_pendingGate)
                {
                    return _pendingRequests.Count;
                }
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="RealtimeRemoteChangeSyncCoordinator" /> class.
        /// </summary>
        public RealtimeRemoteChangeSyncCoordinator(
            ICottonRealtimeClient realtime,
            ISyncSupervisor supervisor,
            IAuthFlow authFlow,
            TimeSpan? debounceInterval = null,
            ISessionRevocationHandler? sessionRevocationHandler = null,
            ILogger<RealtimeRemoteChangeSyncCoordinator>? logger = null,
            TimeSpan? maxDebounceDelay = null,
            TimeProvider? timeProvider = null,
            TimeSpan? connectionRetryInterval = null,
            TimeSpan? connectionAttemptTimeout = null)
        {
            _realtime = realtime ?? throw new ArgumentNullException(nameof(realtime));
            ArgumentNullException.ThrowIfNull(supervisor);
            _authFlow = authFlow ?? throw new ArgumentNullException(nameof(authFlow));
            _connectionRetryInterval = connectionRetryInterval ?? TimeSpan.FromSeconds(15);
            _connectionAttemptTimeout = connectionAttemptTimeout ?? TimeSpan.FromSeconds(30);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_connectionRetryInterval, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_connectionAttemptTimeout, TimeSpan.Zero);
            _sessionRevocationHandler = sessionRevocationHandler ?? NullSessionRevocationHandler.Instance;
            _debounceInterval = debounceInterval ?? DefaultDebounceInterval;
            if (_debounceInterval < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(debounceInterval), "Debounce interval cannot be negative.");
            }

            _maxDebounceDelay = maxDebounceDelay ?? DefaultMaxDebounceDelay;
            if (_maxDebounceDelay < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(maxDebounceDelay), "Maximum debounce delay cannot be negative.");
            }

            _timeProvider = timeProvider ?? TimeProvider.System;
            _logger = logger ?? NullLogger<RealtimeRemoteChangeSyncCoordinator>.Instance;
            _syncRequest = new SyncRequestConnectionRetry(
                supervisor, _connectionRetryInterval, Task.Delay, _logger);
        }

        /// <inheritdoc />
        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await StopCoreAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    Interlocked.Exchange(ref _sessionRevocationRequested, 0);
                    _lifetime = new CancellationTokenSource();
                    _realtime.RemoteFileTreeChanged += OnRemoteFileTreeChanged;
                    _realtime.SessionRevoked += OnSessionRevoked;
                    _realtime.Reconnected += OnReconnected;
                    _realtime.Closed += OnClosed;
                    _isSubscribed = true;
                    _connectionTask = ConnectWithRetryAsync(_lifetime.Token);
                }
                catch
                {
                    await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }

        /// <inheritdoc />
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await StopCoreAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }

        private async Task StopCoreAsync(CancellationToken cancellationToken)
        {
            List<PendingRemoteSyncRequest> pendingSyncs;
            List<Task> cancellations = [];
            CancellationTokenSource? lifetime;
            lock (_pendingGate)
            {
                lifetime = _lifetime;
                _lifetime = null;
                if (lifetime is not null)
                {
                    cancellations.Add(lifetime.CancelAsync());
                }

                pendingSyncs = _pendingRequests.ToList();
                foreach (PendingRemoteSyncRequest pendingSync in pendingSyncs)
                {
                    cancellations.Add(pendingSync.Cancellation.CancelAsync());
                }

                _pendingSync = null;
                _pendingRequests.Clear();
            }

            await Task.WhenAll(cancellations).ConfigureAwait(false);
            if (_connectionTask is not null)
            {
                await _connectionTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                _connectionTask = null;
            }

            await WaitForPendingSyncsAsync(pendingSyncs, cancellationToken).ConfigureAwait(false);
            lifetime?.Dispose();

            if (_isSubscribed)
            {
                _realtime.RemoteFileTreeChanged -= OnRemoteFileTreeChanged;
                _realtime.SessionRevoked -= OnSessionRevoked;
                _realtime.Reconnected -= OnReconnected;
                _realtime.Closed -= OnClosed;
                _isSubscribed = false;
                await _realtime.StopAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private void OnRemoteFileTreeChanged(object? sender, CottonRealtimeEvent change)
        {
            QueueRemoteSync(change.MethodName);
        }

        private void QueueRemoteSync(string methodName)
        {
            lock (_pendingGate)
            {
                CancellationTokenSource? lifetime = _lifetime;
                if (lifetime is null || lifetime.IsCancellationRequested)
                {
                    return;
                }

                if (_pendingSync is not null)
                {
                    _pendingSync.RecordChange(methodName);
                    return;
                }

                PendingRemoteSyncRequest next = new PendingRemoteSyncRequest(
                    CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token),
                    methodName,
                    _timeProvider.GetUtcNow());
                _pendingSync = next;
                _pendingRequests.Add(next);
                next.Runner = RunDebouncedSyncAsync(next);
            }
        }

        private void OnSessionRevoked(object? sender, CottonRealtimeEvent change)
        {
            CancellationToken lifetimeToken;
            lock (_pendingGate)
            {
                CancellationTokenSource? lifetime = _lifetime;
                if (lifetime is null || lifetime.IsCancellationRequested)
                {
                    return;
                }

                lifetimeToken = lifetime.Token;
            }

            if (Interlocked.Exchange(ref _sessionRevocationRequested, 1) == 1)
            {
                return;
            }

            CancelPendingSyncRequests();
            _ = HandleSessionRevokedAsync(change.MethodName, lifetimeToken);
        }

        private async Task HandleSessionRevokedAsync(string methodName, CancellationToken cancellationToken)
        {
            try
            {
                _logger.LogWarning(
                    "Handling server session revocation after realtime event {MethodName}.",
                    methodName);
                await _sessionRevocationHandler.HandleSessionRevokedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Failed to handle server session revocation after realtime event {MethodName}.",
                    methodName);
            }
            finally
            {
                await StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        private async Task RunDebouncedSyncAsync(PendingRemoteSyncRequest request)
        {
            string methodName = request.MethodName;
            try
            {
                while (true)
                {
                    int observedChangeVersion = GetChangeVersion(request);
                    TimeSpan remainingMaxDelay = GetRemainingMaxDebounceDelay(request);
                    if (remainingMaxDelay <= TimeSpan.Zero)
                    {
                        if (!TryGetCurrentMethodName(request, out methodName))
                        {
                            return;
                        }

                        break;
                    }

                    TimeSpan delay = remainingMaxDelay < _debounceInterval
                        ? remainingMaxDelay
                        : _debounceInterval;
                    await Task.Delay(delay, request.Cancellation.Token).ConfigureAwait(false);
                    if (TryGetQuietMethodName(request, observedChangeVersion, out methodName))
                    {
                        break;
                    }
                }

                RemoveCurrentPendingSync(request);
                _logger.LogDebug(
                    "Requesting remote-change sync after realtime event {MethodName}.",
                    methodName);
                await _syncRequest
                    .RequestAllAsync(
                        SyncRunRequest.ForFull(SyncRunCause.RealtimeRemoteChange),
                        "Remote-change sync",
                        request.Cancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Failed to request remote-change sync after realtime event {MethodName}.",
                    methodName);
            }
            finally
            {
                CompletePendingSync(request);
                request.Cancellation.Dispose();
            }
        }

        private int GetChangeVersion(PendingRemoteSyncRequest request)
        {
            lock (_pendingGate)
            {
                return request.ChangeVersion;
            }
        }

        private TimeSpan GetRemainingMaxDebounceDelay(PendingRemoteSyncRequest request)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            TimeSpan elapsed = now - request.CreatedAt;
            return _maxDebounceDelay - elapsed;
        }

        private bool TryGetCurrentMethodName(
            PendingRemoteSyncRequest request,
            out string methodName)
        {
            lock (_pendingGate)
            {
                methodName = request.MethodName;
                return ReferenceEquals(_pendingSync, request);
            }
        }

        private bool TryGetQuietMethodName(
            PendingRemoteSyncRequest request,
            int observedChangeVersion,
            out string methodName)
        {
            lock (_pendingGate)
            {
                methodName = request.MethodName;
                return ReferenceEquals(_pendingSync, request)
                    && request.ChangeVersion == observedChangeVersion;
            }
        }

        private void RemoveCurrentPendingSync(PendingRemoteSyncRequest request)
        {
            lock (_pendingGate)
            {
                if (ReferenceEquals(_pendingSync, request))
                {
                    _pendingSync = null;
                }
            }
        }

        private void CompletePendingSync(PendingRemoteSyncRequest request)
        {
            lock (_pendingGate)
            {
                if (ReferenceEquals(_pendingSync, request))
                {
                    _pendingSync = null;
                }

                _pendingRequests.Remove(request);
            }
        }

        private void CancelPendingSyncRequests()
        {
            List<PendingRemoteSyncRequest> pendingSyncs;
            lock (_pendingGate)
            {
                _pendingSync = null;
                pendingSyncs = _pendingRequests.ToList();
                foreach (PendingRemoteSyncRequest pendingSync in pendingSyncs)
                {
                    pendingSync.Cancellation.Cancel();
                }
            }
        }

        private static async Task WaitForPendingSyncsAsync(
            IReadOnlyList<PendingRemoteSyncRequest> pendingSyncs,
            CancellationToken cancellationToken)
        {
            Task[] runners = pendingSyncs
                .Select(static request => request.Runner)
                .OfType<Task>()
                .ToArray();
            if (runners.Length == 0)
            {
                return;
            }

            await Task.WhenAll(runners).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
