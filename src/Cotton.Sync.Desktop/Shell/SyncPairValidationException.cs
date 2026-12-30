// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.Desktop.Shell
{
    internal class SyncPairValidationException(IReadOnlyList<SyncPairValidationError> errors) : Exception(CreateMessage(errors))
    {
        public IReadOnlyList<SyncPairValidationError> Errors { get; } = errors ?? throw new ArgumentNullException(nameof(errors));

        private static string CreateMessage(IReadOnlyList<SyncPairValidationError> errors)
        {
            ArgumentNullException.ThrowIfNull(errors);
            return errors.Count == 0
                ? "Sync pair validation failed."
                : string.Join(Environment.NewLine, errors.Select(static error => error.Message));
        }
    }
}
