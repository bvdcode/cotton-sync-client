// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesConnection(
        string localRootPath,
        WindowsCloudFilesConnectionKey connectionKey,
        Action<WindowsCloudFilesConnectionKey> disconnect,
        IDisposable? lifetime = null) : IDisposable
    {
        private readonly Action<WindowsCloudFilesConnectionKey> _disconnect = disconnect ?? throw new ArgumentNullException(nameof(disconnect));
        private readonly IDisposable? _lifetime = lifetime;
        private int _disposed;

        public string LocalRootPath { get; } = string.IsNullOrWhiteSpace(localRootPath)
                ? throw new ArgumentException("Sync root path is required.", nameof(localRootPath))
                : localRootPath;

        public WindowsCloudFilesConnectionKey ConnectionKey { get; } = connectionKey;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try
                {
                    _disconnect(ConnectionKey);
                }
                finally
                {
                    _lifetime?.Dispose();
                }
            }
        }
    }
}
