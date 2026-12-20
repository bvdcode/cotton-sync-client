// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Network;

namespace Cotton.Sync.Desktop.Composition
{
    internal interface IDesktopSyncApplicationFactory
    {
        TransferBandwidth Bandwidth { get; }

        DesktopSyncApplicationHost Create(Uri serverUrl);
    }
}
