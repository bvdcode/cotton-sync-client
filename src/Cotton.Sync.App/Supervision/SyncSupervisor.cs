// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.Status;
using Cotton.Sync.App.SyncPairs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotton.Sync.App.Supervision
{
    /// <summary>
    /// Coordinates sync pair runners and publishes aggregate application status.
    /// </summary>
    public class SyncSupervisor : ISyncSupervisor
    {
        private static readonly TimeSpan DefaultActiveStatusPublishInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan DefaultPendingFilesRetryDelay = TimeSpan.FromSeconds(15);
        private readonly SemaphoreSlim _operationGate = new(1, 1);
        private readonly ConcurrentDictionary<Guid, ISyncPairRunner> _runners = [];
        private readonly TimeSpan _activeStatusPublishInterval;
        private readonly ILogger<SyncSupervisor> _logger;
        private readonly PendingLocalFilesRetry _pendingFilesRetry;
        private readonly ISyncPairRunnerFactory _runnerFactory;
        private readonly IAppStatusPublisher _statusPublisher;
        private readonly ISyncPairSettingsStore _syncPairs;

        /// <summary>
        /// Initializes a new instance of the <see cref="SyncSupervisor" /> class.
        /// </summary>
        public SyncSupervisor(
            ISyncPairSettingsStore syncPairs,
            ISyncPairRunnerFactory runnerFactory,
            IAppStatusPublisher statusPublisher,
            TimeSpan? activeStatusPublishInterval = null,
            ILogger<SyncSupervisor>? logger = null,
            TimeSpan? pendingFilesRetryDelay = null)
        {
            _syncPairs = syncPairs ?? throw new ArgumentNullException(nameof(syncPairs));
            _runnerFactory = runnerFactory ?? throw new ArgumentNullException(nameof(runnerFactory));
            _statusPublisher = statusPublisher ?? throw new ArgumentNullException(nameof(statusPublisher));
            _activeStatusPublishInterval = activeStatusPublishInterval ?? DefaultActiveStatusPublishInterval;
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_activeStatusPublishInterval, TimeSpan.Zero);
            _logger = logger ?? NullLogger<SyncSupervisor>.Instance;
            TimeSpan retryDelay = pendingFilesRetryDelay ?? DefaultPendingFilesRetryDelay;
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retryDelay, TimeSpan.Zero);
            _pendingFilesRetry = new PendingLocalFilesRetry(RetryPendingLocalFilesAsync, retryDelay, _logger);
        }

        /// <inheritdoc />
        public IReadOnlyList<SyncPairStatus> CurrentStatuses => CreatePairStatusSnapshot();

        /// <inheritdoc />
        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            await StartAsync(startPaused: false, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task StartAsync(bool startPaused, CancellationToken cancellationToken = default)
        {
            SyncAppStatus status;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await StopRunnersAsync(cancellationToken).ConfigureAwait(false);
                _runners.Clear();
                try
                {
                    await _syncPairs.InitializeAsync(cancellationToken).ConfigureAwait(false);
                    IReadOnlyList<SyncPairSettings> syncPairs = await _syncPairs.ListAsync(cancellationToken).ConfigureAwait(false);
                    foreach (SyncPairSettings syncPair in syncPairs)
                    {
                        ISyncPairRunner runner = _runnerFactory.Create(syncPair);
                        _runners[syncPair.Id] = runner;
                        await runner.StartAsync(cancellationToken).ConfigureAwait(false);
                        if (startPaused)
                        {
                            await runner.PauseAsync(cancellationToken).ConfigureAwait(false);
                        }
                    }

                    status = CreateAppStatusSnapshot();
                }
                catch
                {
                    await StopRunnersAsync(CancellationToken.None).ConfigureAwait(false);
                    _runners.Clear();
                    throw;
                }
            }
            finally
            {
                _operationGate.Release();
            }

            _statusPublisher.Publish(status);
        }

        /// <inheritdoc />
        public Task SyncAllAsync(CancellationToken cancellationToken = default)
        {
            return SyncAllAsync(SyncRunRequest.Full, cancellationToken);
        }

        /// <inheritdoc />
        public async Task SyncAllAsync(
            SyncRunRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            IReadOnlyList<ISyncPairRunner> runners;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                runners = _runners.Values.ToList();
            }
            finally
            {
                _operationGate.Release();
            }

            IReadOnlyList<Exception> failures = await SyncRunnersAndCollectFailuresAsync(runners, request, cancellationToken)
                .ConfigureAwait(false);

            _statusPublisher.Publish(CreateAppStatusSnapshot());
            ThrowIfAnySyncFailures(failures);
        }

        /// <inheritdoc />
        public async Task SyncNowAsync(Guid syncPairId, CancellationToken cancellationToken = default)
        {
            await SyncNowAsync(syncPairId, SyncRunRequest.Full, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task SyncNowAsync(Guid syncPairId, SyncRunRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            ISyncPairRunner runner;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                runner = GetRunner(syncPairId);
            }
            finally
            {
                _operationGate.Release();
            }

            await SyncRunnerAndPublishActiveStatusAsync(runner, request, cancellationToken).ConfigureAwait(false);

            _statusPublisher.Publish(CreateAppStatusSnapshot());
        }

        /// <inheritdoc />
        public async Task PauseAllAsync(CancellationToken cancellationToken = default)
        {
            SyncAppStatus status;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (ISyncPairRunner runner in _runners.Values)
                {
                    await runner.PauseAsync(cancellationToken).ConfigureAwait(false);
                }

                status = CreateAppStatusSnapshot();
            }
            finally
            {
                _operationGate.Release();
            }

            _statusPublisher.Publish(status);
        }

        /// <inheritdoc />
        public async Task PauseAsync(Guid syncPairId, CancellationToken cancellationToken = default)
        {
            SyncAppStatus status;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await GetRunner(syncPairId).PauseAsync(cancellationToken).ConfigureAwait(false);
                status = CreateAppStatusSnapshot();
            }
            finally
            {
                _operationGate.Release();
            }

            _statusPublisher.Publish(status);
        }

        /// <inheritdoc />
        public async Task ResumeAllAsync(CancellationToken cancellationToken = default)
        {
            SyncAppStatus status;
            IReadOnlyList<ISyncPairRunner> resumedRunners;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (ISyncPairRunner runner in _runners.Values)
                {
                    await runner.ResumeAsync(cancellationToken).ConfigureAwait(false);
                }

                resumedRunners = _runners.Values
                    .Where(static runner => runner.Status.State != SyncPairRunState.Disabled)
                    .ToList();
                status = CreateAppStatusSnapshot();
            }
            finally
            {
                _operationGate.Release();
            }

            _statusPublisher.Publish(status);
            await SyncRunnersAsync(
                    resumedRunners,
                    SyncRunRequest.ForFull(SyncRunCause.Resume),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task ResumeAsync(Guid syncPairId, CancellationToken cancellationToken = default)
        {
            SyncAppStatus status;
            ISyncPairRunner? resumedRunner;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ISyncPairRunner runner = GetRunner(syncPairId);
                await runner.ResumeAsync(cancellationToken).ConfigureAwait(false);
                resumedRunner = runner.Status.State == SyncPairRunState.Disabled ? null : runner;
                status = CreateAppStatusSnapshot();
            }
            finally
            {
                _operationGate.Release();
            }

            _statusPublisher.Publish(status);
            if (resumedRunner is not null)
            {
                await SyncRunnerAndPublishActiveStatusAsync(
                        resumedRunner,
                        SyncRunRequest.ForFull(SyncRunCause.Resume),
                        cancellationToken)
                    .ConfigureAwait(false);
                _statusPublisher.Publish(CreateAppStatusSnapshot());
            }
        }

        /// <inheritdoc />
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            SyncAppStatus status;
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await StopRunnersAsync(cancellationToken).ConfigureAwait(false);
                IReadOnlyList<SyncPairStatus> stoppedStatuses = CreatePairStatusSnapshot();
                _runners.Clear();
                status = new SyncAppStatus(
                    _statusPublisher.Current.IsAuthenticated,
                    stoppedStatuses,
                    DateTime.UtcNow);
            }
            finally
            {
                _operationGate.Release();
            }

            _statusPublisher.Publish(status);
        }

        private async Task StopRunnersAsync(CancellationToken cancellationToken)
        {
            foreach (ISyncPairRunner runner in _runners.Values)
            {
                await runner.StopAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task SyncRunnersAsync(
            IReadOnlyList<ISyncPairRunner> runners,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<Exception> failures = await SyncRunnersAndCollectFailuresAsync(runners, request, cancellationToken)
                .ConfigureAwait(false);

            if (runners.Count > 0)
            {
                _statusPublisher.Publish(CreateAppStatusSnapshot());
            }

            ThrowIfAnySyncFailures(failures);
        }

        private async Task<IReadOnlyList<Exception>> SyncRunnersAndCollectFailuresAsync(
            IReadOnlyList<ISyncPairRunner> runners,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            List<Exception>? failures = null;
            foreach (ISyncPairRunner runner in runners)
            {
                try
                {
                    await SyncRunnerAndPublishActiveStatusAsync(runner, request, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _logger.LogError(
                        exception,
                        "Sync runner failed for {SyncPairId}.",
                        runner.SyncPairId);
                    (failures ??= []).Add(exception);
                }
            }

            return failures is null ? Array.Empty<Exception>() : failures;
        }

        private Task SyncRunnerAndPublishActiveStatusAsync(
            ISyncPairRunner runner,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            return RunAndPublishActiveStatusAsync(runner, () => runner.SyncNowAsync(request, cancellationToken), cancellationToken);
        }

        private async Task RetryPendingLocalFilesAsync(ISyncPairRunner runner)
        {
            await RunAndPublishActiveStatusAsync(
                    runner,
                    () => runner.RetryPendingLocalFilesAsync(),
                    CancellationToken.None)
                .ConfigureAwait(false);
            _statusPublisher.Publish(CreateAppStatusSnapshot());
        }

        private async Task RunAndPublishActiveStatusAsync(
            ISyncPairRunner runner,
            Func<Task> syncAsync,
            CancellationToken cancellationToken)
        {
            Task syncTask;
            try
            {
                syncTask = syncAsync();
            }
            catch
            {
                _statusPublisher.Publish(CreateAppStatusSnapshot());
                throw;
            }

            try
            {
                await PublishActiveStatusUntilSyncCompletesAsync(syncTask, cancellationToken).ConfigureAwait(false);
                await syncTask.ConfigureAwait(false);
            }
            catch
            {
                _statusPublisher.Publish(CreateAppStatusSnapshot());
                throw;
            }
            finally
            {
                _pendingFilesRetry.Observe(runner);
            }
        }

        private async Task PublishActiveStatusUntilSyncCompletesAsync(
            Task syncTask,
            CancellationToken cancellationToken)
        {
            _statusPublisher.Publish(CreateAppStatusSnapshot());
            while (!syncTask.IsCompleted)
            {
                Task delayTask = Task.Delay(_activeStatusPublishInterval, cancellationToken);
                Task completedTask;
                try
                {
                    completedTask = await Task.WhenAny(syncTask, delayTask).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (completedTask == syncTask)
                {
                    return;
                }

                try
                {
                    await delayTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (!syncTask.IsCompleted)
                {
                    _statusPublisher.Publish(CreateAppStatusSnapshot());
                }
            }
        }

        private static void ThrowIfAnySyncFailures(IReadOnlyList<Exception> failures)
        {
            if (failures.Count == 0)
            {
                return;
            }

            if (failures.Count == 1)
            {
                ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }

            throw new AggregateException("One or more sync folders failed.", failures);
        }

        private ISyncPairRunner GetRunner(Guid syncPairId)
        {
            if (_runners.TryGetValue(syncPairId, out ISyncPairRunner? runner))
            {
                return runner;
            }

            throw new InvalidOperationException($"Sync pair runner is not started: {syncPairId}.");
        }

        private SyncAppStatus CreateAppStatusSnapshot()
        {
            return new SyncAppStatus(
                _statusPublisher.Current.IsAuthenticated,
                CreatePairStatusSnapshot(),
                DateTime.UtcNow);
        }

        private IReadOnlyList<SyncPairStatus> CreatePairStatusSnapshot()
        {
            return _runners.Values
                .Select(static runner => runner.Status)
                .OrderBy(static status => status.DisplayName, StringComparer.Ordinal)
                .ThenBy(static status => status.SyncPairId)
                .ToList();
        }
    }
}
