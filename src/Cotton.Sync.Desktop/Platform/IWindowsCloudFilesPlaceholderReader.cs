// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Platform
{
    /// <summary>
    /// Reads placeholders of one sync root, checking the root and every parent directory only once.
    /// </summary>
    internal interface IWindowsCloudFilesPlaceholderReader
    {
        WindowsCloudFilesPlaceholderState GetState(string? relativePath = null);

        byte[] GetIdentity(string relativePath);
    }
}
