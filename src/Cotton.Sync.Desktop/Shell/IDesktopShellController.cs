// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Auth;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Diagnostics;
using Cotton.Sync.Desktop.Updates;
using Cotton.Sync.Desktop.Auth;

namespace Cotton.Sync.Desktop.Shell
{
    internal interface IDesktopShellController : IDisposable, IAsyncDisposable
    {
        event EventHandler<DesktopSyncStatusSnapshot>? StatusChanged;

        event EventHandler<DesktopActivitySnapshot>? ActivityReported;

        event EventHandler<DesktopSessionRevocationSnapshot>? SessionRevoked;

        event EventHandler<DesktopTransferProgressSnapshot>? TransferProgressChanged;

        event EventHandler<DesktopRunProgressSnapshot>? RunProgressChanged;

        Task<DesktopShellSnapshot> LoadAsync(CancellationToken cancellationToken = default);

        Task<DesktopTokenStorageCapabilitySnapshot> CheckTokenStorageAsync(CancellationToken cancellationToken = default);

        Task ApproveUnencryptedTokenStorageAsync(CancellationToken cancellationToken = default);

        Task<DesktopStoredSessionRestoreSnapshot> RestoreStoredSessionAsync(
            string serverUrl,
            CancellationToken cancellationToken = default);

        Task<DesktopServerProbeResult> ProbeServerAsync(string serverUrl, CancellationToken cancellationToken = default);

        Task<AuthSession> SignInAsync(DesktopSignInRequest request, CancellationToken cancellationToken = default);

        Task<AuthSession> SignInWithBrowserAsync(string serverUrl, CancellationToken cancellationToken = default);

        Task<DesktopRemoteFolderListSnapshot> ListRemoteFoldersAsync(string remotePath, CancellationToken cancellationToken = default);

        Task<DesktopRemoteFolderSnapshot> CreateRemoteFolderAsync(
            string parentPath,
            string folderName,
            CancellationToken cancellationToken = default);

        Task SignOutAsync(CancellationToken cancellationToken = default);

        Task<SyncPairSettings> AddSyncPairAsync(DesktopSyncPairRequest request, CancellationToken cancellationToken = default);

        Task SetSyncPairEnabledAsync(Guid syncPairId, bool enabled, CancellationToken cancellationToken = default);

        Task RenameSyncPairAsync(Guid syncPairId, string displayName, CancellationToken cancellationToken = default);

        Task RemoveSyncPairAsync(Guid syncPairId, CancellationToken cancellationToken = default);

        Task SyncAllAsync(
            CancellationToken cancellationToken = default,
            Guid? syncPairId = null,
            RemoteDeletePlanApproval? approvedRemoteDeletePlan = null,
            bool restoreMissingLocalFiles = false);

        Task PauseAllAsync(CancellationToken cancellationToken = default);

        Task ResumeAllAsync(CancellationToken cancellationToken = default);

        Task OpenFolderAsync(string localPath, CancellationToken cancellationToken = default);

        Task OpenWebAsync(CancellationToken cancellationToken = default);

        Task SetStartWithOperatingSystemAsync(bool enabled, CancellationToken cancellationToken = default);

        Task SetNotificationsEnabledAsync(bool enabled, CancellationToken cancellationToken = default);

        Task SetBandwidthAsync(BandwidthPreferences preferences, CancellationToken cancellationToken = default);

        Task SetThemeModeAsync(AppThemeMode themeMode, CancellationToken cancellationToken = default);

        Task<DesktopSelfTestSnapshot> RunSelfTestAsync(CancellationToken cancellationToken = default);

        Task<DesktopUpdateStatusSnapshot> CheckForUpdateAsync(
            DesktopUpdateCheckSource source = DesktopUpdateCheckSource.Manual,
            CancellationToken cancellationToken = default);

        Task<DesktopUpdateStatusSnapshot> DownloadUpdateAsync(
            DesktopUpdateCheckSource source = DesktopUpdateCheckSource.Download,
            IProgress<DesktopUpdateDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default);

        Task<DesktopUpdateInstallResult> InstallDownloadedUpdateAsync(string installerPath, CancellationToken cancellationToken = default);

        Task<string> ExportDiagnosticsAsync(CancellationToken cancellationToken = default);

        Task<string> ExportDiagnosticsAsync(
            DesktopDiagnosticsExportOptions options,
            CancellationToken cancellationToken = default);
    }
}
