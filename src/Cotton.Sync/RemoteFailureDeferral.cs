// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Microsoft.Extensions.Logging;

namespace Cotton.Sync
{
    internal static class RemoteFailureDeferral
    {
        private const string Details = "Cotton Cloud is temporarily unavailable. Cotton Sync will retry automatically.";

        public static void Defer(
            SyncRunResult result,
            SyncRunOptions options,
            ILogger logger,
            string relativePath,
            Exception exception)
        {
            logger.LogWarning(exception, "Deferred {RelativePath} after a temporary remote failure.", relativePath);
            result.RecordDeferredRemoteFailure(relativePath, exception);
            SyncActivityReporter.Record(
                result,
                options,
                SyncActivityKind.Skipped,
                relativePath,
                Details,
                publishActivityProgress: false);
        }
    }
}
