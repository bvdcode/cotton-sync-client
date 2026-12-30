// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.LocalChanges
{
    internal class ProviderWriteBurstScope(string rootPath)
    {
        public string RootPath { get; set; } = rootPath;

        public int ActiveCount { get; set; } = 1;

        public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.MaxValue;

        public HashSet<string> RegisteredPathKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
