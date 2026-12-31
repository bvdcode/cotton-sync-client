// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Cotton;
using Cotton.Nodes;
using Cotton.Models;
using Cotton.Sdk;
using Cotton.Sync.App.Auth;
using Cotton.Sync.App.Activities;
using Cotton.Sync.App.Platform;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.Status;
using Cotton.Sync.App.SyncApplication;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Auth;
using Cotton.Sync.Desktop.Composition;
using Cotton.Sync.Desktop.Diagnostics;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Desktop.Startup;
using Cotton.Sync.Desktop.Updates;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
using AppRunProgress = Cotton.Sync.App.Progress.AppRunProgress;
using AppTransferProgress = Cotton.Sync.App.Progress.AppTransferProgress;

namespace Cotton.Sync.Desktop.Shell
{
    internal partial class DesktopShellController
    {
        private void StartSessionSyncInBackground(DesktopSyncApplicationHost host, string source)
        {
            _ = Task.Run(() => KeepSessionSyncStartedAsync(host, source));
        }

        private async Task KeepSessionSyncStartedAsync(DesktopSyncApplicationHost host, string source)
        {
            TimeSpan retryDelay = _syncStartupRetryBaseDelay;
            string? reportedMessage = null;
            while (ReferenceEquals(_host, host))
            {
                TimeSpan delay = _syncStartupRetryBaseDelay;
                try
                {
                    await EnsureSyncStartedAsync(host, CancellationToken.None).ConfigureAwait(false);
                    retryDelay = _syncStartupRetryBaseDelay;
                    reportedMessage = null;
                }
                catch (Exception exception)
                {
                    delay = retryDelay;
                    retryDelay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, SyncStartupRetryMaxDelay.Ticks));
                    Trace.TraceWarning(
                        "Failed to start desktop sync after {0}. Retrying after {1} seconds: {2}",
                        source,
                        delay.TotalSeconds,
                        exception);
                    if (!ReferenceEquals(_host, host))
                    {
                        return;
                    }

                    string message = DesktopActionRequiredMessageResolver.FromException(exception);
                    if (!string.Equals(message, reportedMessage, StringComparison.Ordinal))
                    {
                        reportedMessage = message;
                        ActivityReported?.Invoke(
                            this,
                            new DesktopActivitySnapshot("Error", string.Empty, message, DateTime.UtcNow));
                    }
                }

                await Task.Delay(delay).ConfigureAwait(false);
            }
        }

        private void StartInitialSyncInBackground(DesktopSyncApplicationHost host, Guid syncPairId, string localPath)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    if (!ReferenceEquals(_host, host))
                    {
                        return;
                    }

                    await host.App
                        .SyncNowAsync(
                            syncPairId,
                            SyncRunRequest.ForFull(SyncRunCause.InitialPopulation),
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    Trace.TraceWarning(
                        "Failed to request initial sync for newly added Cotton Sync folder {0}: {1}",
                        syncPairId,
                        exception);
                    if (!ReferenceEquals(_host, host))
                    {
                        return;
                    }

                    ActivityReported?.Invoke(
                        this,
                        new DesktopActivitySnapshot(
                            "Error",
                            localPath,
                            DesktopActionRequiredMessageResolver.FromException(exception),
                            DateTime.UtcNow));
                }
            });
        }

        private async Task EnsureReleaseSecureTokenStorageAsync(CancellationToken cancellationToken)
        {
            DesktopTokenStorageCapabilitySnapshot tokenStorage = await _tokenStorageVerifier(cancellationToken)
                .ConfigureAwait(false);
            if (tokenStorage.IsUsable)
            {
                return;
            }

            throw new TokenStorageUnavailableException(CreateTokenStorageUnavailableMessage(tokenStorage));
        }

        private async Task<string?> GetStoredSessionStorageErrorAsync(CancellationToken cancellationToken)
        {
            DesktopTokenStorageCapabilitySnapshot tokenStorage;
            using CancellationTokenSource verificationCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            verificationCancellation.CancelAfter(_tokenStorageVerificationTimeout);
            try
            {
                tokenStorage = await _tokenStorageVerifier(verificationCancellation.Token)
                    .WaitAsync(verificationCancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Trace.TraceWarning(
                    "Skipping desktop session restore because token storage verification timed out after {0} seconds.",
                    _tokenStorageVerificationTimeout.TotalSeconds);
                DesktopAuthDiagnosticsState.RecordSessionRestoreSkipped("skippedTokenStorageVerificationTimeout");
                return "Saved session storage is not ready. If prompted, unlock your desktop keyring. "
                    + "Cotton Sync will retry automatically.";
            }

            if (tokenStorage.IsUsable)
            {
                return null;
            }

            Trace.TraceWarning(
                "Skipping desktop session restore because token storage is not release secure: {0}",
                tokenStorage.Details);
            DesktopAuthDiagnosticsState.RecordSessionRestoreSkipped("skippedTokenStorageUnavailable");
            return CreateTokenStorageUnavailableMessage(tokenStorage);
        }

        private static string CreateTokenStorageUnavailableMessage(DesktopTokenStorageCapabilitySnapshot tokenStorage)
        {
            return "Secure token storage is unavailable: "
                + tokenStorage.Details
                + ". Check the sign-in storage options before signing in.";
        }
    }
}
