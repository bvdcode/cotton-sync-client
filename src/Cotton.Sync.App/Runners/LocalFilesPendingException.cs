// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.Runners
{
    /// <summary>
    /// Reports a pass that left local files for an automatic retry.
    /// </summary>
    public class LocalFilesPendingException(
        string relativePath,
        SyncRunRequest retryRequest,
        string message,
        Exception? innerException = null)
        : Exception(message, innerException)
    {
        /// <summary>
        /// Gets the first local path that was not ready.
        /// </summary>
        public string RelativePath { get; } = relativePath;

        /// <summary>
        /// Gets the request that covers every unfinished path.
        /// </summary>
        public SyncRunRequest RetryRequest { get; } = retryRequest;
    }
}
