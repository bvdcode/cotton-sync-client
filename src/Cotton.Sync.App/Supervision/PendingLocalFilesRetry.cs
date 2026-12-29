// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Collections.Concurrent;
using Cotton.Sync.App.Runners;
using Microsoft.Extensions.Logging;

namespace Cotton.Sync.App.Supervision
{
    internal class PendingLocalFilesRetry(
        Func<ISyncPairRunner, Task> retryAsync,
        TimeSpan initialDelay,
        ILogger logger)
    {
        private const int MaximumDelayMultiplier = 8;
        private readonly ConcurrentDictionary<ISyncPairRunner, bool> _activeRunners = [];

        public void Observe(ISyncPairRunner runner)
        {
            if (runner.HasPendingLocalFiles && _activeRunners.TryAdd(runner, true))
            {
                _ = RunAsync(runner);
            }
        }

        private async Task RunAsync(ISyncPairRunner runner)
        {
            TimeSpan maximumDelay = initialDelay * MaximumDelayMultiplier;
            TimeSpan delay = initialDelay;
            while (true)
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (!runner.HasPendingLocalFiles)
                {
                    break;
                }

                try
                {
                    await retryAsync(runner).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    logger.LogWarning(
                        exception,
                        "Retrying unavailable local files failed for {SyncPairId}.",
                        runner.SyncPairId);
                }

                delay = delay * 2 < maximumDelay ? delay * 2 : maximumDelay;
            }

            _activeRunners.TryRemove(runner, out _);
            Observe(runner);
        }
    }
}
