// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Cotton.Sdk;
using Cotton.Sync.App.Auth;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Desktop.Startup;
using Cotton.Sync.Desktop.Updates;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.ViewModels
{
    internal partial class ShellViewModel
    {
        private async Task PauseAsync()
        {
            int sessionRevision = Volatile.Read(ref _sessionEventRevision);
            IsSyncPausePending = true;
            GlobalStatus = "Pausing";
            ActionRequiredMessage = string.Empty;
            SetAllPairStatuses("Pausing", enabledOnly: true);
            RefreshCurrentProgressText();
            AddActivity("Sync", string.Empty, "Synchronization pause requested");
            try
            {
                await _controller.PauseAllAsync().ConfigureAwait(true);
                if (!IsCurrentSessionRevision(sessionRevision) || !CanApplySessionEvents)
                {
                    return;
                }

                GlobalStatus = "Paused";
                SetAllPairStatuses("Paused", enabledOnly: true);
                ClearTransferProgress();
                ClearRunProgress();
                foreach (SyncPairRowViewModel syncPair in SyncPairs)
                {
                    ClearSyncPairProgress(syncPair);
                }

                RefreshCurrentProgressText();
                AddActivity("Sync", string.Empty, "Synchronization paused");
            }
            catch (Exception exception) when (!IsCurrentSessionRevision(sessionRevision))
            {
                Trace.TraceError(exception.ToString());
            }
            finally
            {
                if (IsCurrentSessionRevision(sessionRevision))
                {
                    IsSyncPausePending = false;
                }
            }
        }

        private async Task ResumeAsync()
        {
            int sessionRevision = Volatile.Read(ref _sessionEventRevision);
            GlobalStatus = "Resuming";
            ActionRequiredMessage = string.Empty;
            SetAllPairStatuses("Idle", enabledOnly: true);
            RefreshCurrentProgressText();
            try
            {
                await _controller.ResumeAllAsync().ConfigureAwait(true);
                if (!IsCurrentSessionRevision(sessionRevision)
                    || !CanApplySessionEvents
                    || IsSyncPaused
                    || IsSyncPausePending)
                {
                    return;
                }

                GlobalStatus = "Ready";
                RefreshCurrentProgressText();
                AddActivity("Sync", string.Empty, "Synchronization resumed");
            }
            catch (Exception exception) when (!IsCurrentSessionRevision(sessionRevision))
            {
                Trace.TraceError(exception.ToString());
            }
        }

        private async Task SyncNowAsync()
        {
            int sessionRevision = Volatile.Read(ref _sessionEventRevision);
            try
            {
                await _controller.SyncAllAsync().ConfigureAwait(true);
                if (!IsCurrentSessionRevision(sessionRevision)
                    || !CanApplySessionEvents
                    || IsSyncPaused
                    || IsSyncPausePending)
                {
                    return;
                }

                string actionRequiredMessage = ResolveCurrentSyncPairActionRequiredMessage();
                if (!string.IsNullOrWhiteSpace(actionRequiredMessage))
                {
                    GlobalStatus = "Action required";
                    ActionRequiredMessage = actionRequiredMessage;
                    RefreshCurrentProgressText();
                    return;
                }

                GlobalStatus = "Checked for changes";
                ActionRequiredMessage = string.Empty;
                RefreshCurrentProgressText();
                AddActivity("Sync", string.Empty, "Manual sync completed");
            }
            catch (Exception exception) when (!IsCurrentSessionRevision(sessionRevision))
            {
                Trace.TraceError(exception.ToString());
            }
        }

        private Task ApproveRemoteMassDeleteAsync()
        {
            return ResolveRemoteMassDeleteAsync(restoreMissingLocalFiles: false);
        }

        private Task KeepRemoteMassDeleteAsync()
        {
            return ResolveRemoteMassDeleteAsync(restoreMissingLocalFiles: true);
        }

        private async Task ResolveRemoteMassDeleteAsync(bool restoreMissingLocalFiles)
        {
            if (!TryResolveRemoteMassDeleteApproval(
                    out Guid syncPairId,
                    out RemoteDeletePlanApproval approval))
            {
                return;
            }

            int sessionRevision = Volatile.Read(ref _sessionEventRevision);
            IsBusy = true;
            try
            {
                await _controller
                    .SyncAllAsync(
                        syncPairId: syncPairId,
                        approvedRemoteDeletePlan: approval,
                        restoreMissingLocalFiles: restoreMissingLocalFiles)
                    .ConfigureAwait(true);
                if (!IsCurrentSessionRevision(sessionRevision)
                    || !CanApplySessionEvents
                    || IsSyncPaused
                    || IsSyncPausePending)
                {
                    return;
                }

                string actionRequiredMessage = ResolveCurrentSyncPairActionRequiredMessage();
                if (!string.IsNullOrWhiteSpace(actionRequiredMessage))
                {
                    GlobalStatus = "Action required";
                    ActionRequiredMessage = actionRequiredMessage;
                    RefreshCurrentProgressText();
                    return;
                }

                GlobalStatus = "Checked for changes";
                ActionRequiredMessage = string.Empty;
                RefreshCurrentProgressText();
                AddActivity(
                    "Sync",
                    string.Empty,
                    restoreMissingLocalFiles
                        ? "Cloud files restored locally"
                        : "Approved remote delete plan completed");
            }
            catch (Exception exception) when (!IsCurrentSessionRevision(sessionRevision))
            {
                Trace.TraceError(exception.ToString());
            }
            finally
            {
                if (IsCurrentSessionRevision(sessionRevision))
                {
                    IsBusy = false;
                }
            }
        }

        private async Task SelfTestAsync()
        {
            IsBusy = true;
            try
            {
                DesktopSelfTestSnapshot result = await _controller.RunSelfTestAsync().ConfigureAwait(true);
                string selfTestActionRequiredMessage = DesktopActionRequiredMessageResolver.FromSelfTest(result);
                string syncPairActionRequiredMessage = ResolveCurrentSyncPairActionRequiredMessage();
                string actionRequiredMessage = string.IsNullOrWhiteSpace(selfTestActionRequiredMessage)
                    ? syncPairActionRequiredMessage
                    : selfTestActionRequiredMessage;
                SetDesktopSyncChangesApiUnavailable(HasMissingDesktopSyncChangesApiFailure(result));
                GlobalStatus = string.IsNullOrWhiteSpace(actionRequiredMessage) ? "Self-test passed" : "Action required";
                ActionRequiredMessage = actionRequiredMessage;
                SelfTestItems.Clear();
                foreach (DesktopSelfTestItemSnapshot item in result.Items)
                {
                    SelfTestItems.Add(new SelfTestItemRowViewModel
                    {
                        Name = item.Name,
                        Details = item.Details,
                        Passed = item.Passed,
                        Skipped = item.Skipped,
                    });
                    AddActivity(
                        item.Skipped ? "Info" : item.Passed ? "Check" : "Warning",
                        item.Name,
                        item.Skipped ? "Skipped: " + item.Details : item.Passed ? item.Details : "Failed: " + item.Details);
                }
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
