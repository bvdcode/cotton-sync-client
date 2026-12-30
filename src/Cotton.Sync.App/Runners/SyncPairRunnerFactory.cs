// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotton.Sync.App.Runners
{
    /// <summary>
    /// Creates sync pair runners using a shared sync-work adapter.
    /// </summary>
    public class SyncPairRunnerFactory(
        ISyncPairWork work,
        SyncPairRunnerRetryOptions? retryOptions = null,
        ILoggerFactory? loggerFactory = null) : ISyncPairRunnerFactory
    {
        private readonly SyncPairRunnerRetryOptions _retryOptions = (retryOptions ?? SyncPairRunnerRetryOptions.Default).Normalize();
        private readonly ILoggerFactory _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        private readonly ISyncPairWork _work = work ?? throw new ArgumentNullException(nameof(work));

        /// <inheritdoc />
        public ISyncPairRunner Create(SyncPairSettings syncPair)
        {
            return new SyncPairRunner(
                syncPair,
                _work,
                _retryOptions,
                _loggerFactory.CreateLogger<SyncPairRunner>());
        }
    }
}
