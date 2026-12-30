// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sdk.Auth;

namespace Cotton.Sync.App.Auth
{
    /// <summary>
    /// Represents a terminal browser app-code sign-in failure.
    /// </summary>
    public class AppCodeBrowserSignInException(
        AppCodePollStatus status,
        string message,
        string? error,
        Exception? innerException = null) : InvalidOperationException(message, innerException)
    {
        /// <summary>
        /// Gets the terminal polling status.
        /// </summary>
        public AppCodePollStatus Status { get; } = status;

        /// <summary>
        /// Gets the server error code when one was returned.
        /// </summary>
        public string? Error { get; } = error;
    }
}
