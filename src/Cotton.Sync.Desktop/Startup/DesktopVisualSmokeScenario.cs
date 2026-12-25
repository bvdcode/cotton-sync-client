// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Startup
{
    internal enum DesktopVisualSmokeScenario
    {
        Connecting,
        SignInError,
        AddFolder,
        AddFolderManyRemoteFolders,
        EmptyDashboard,
        Dashboard,
        TrayPanel,
        FolderControls,
        Progress,
        LongProgress,
        ManySmallDownload,
        HydrationProgress,
        DehydrationProgress,
        HighPressureStarting,
        VirtualFilesSeeding,
        UpdateDownloadProgress,
        UpdateInstallProgress,
        Settings,
        SettingsDiagnostics,
        Error,
        MetadataIncomplete,
        DehydrationIncomplete,
        Offline,
        MissingLocalRoot,
        Conflict,
    }
}
