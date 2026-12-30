// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.RemoteChanges
{
    internal class PendingRemoteSyncRequest(
        CancellationTokenSource cancellation,
        string methodName,
        DateTimeOffset createdAt)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;

        public DateTimeOffset CreatedAt { get; } = createdAt;

        public string MethodName { get; private set; } = methodName;

        public int ChangeVersion { get; private set; }

        public Task? Runner { get; set; }

        public void RecordChange(string methodName)
        {
            MethodName = methodName;
            ChangeVersion++;
        }
    }
}
