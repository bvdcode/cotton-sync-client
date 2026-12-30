// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Shell;

namespace Cotton.Sync.Desktop.ViewModels
{
    internal partial class ShellViewModel
    {
        public double DashboardTransferValue => TryCalculateAggregateRunTransferBytes(out long completed, out long total)
            ? 100d * completed / total
            : 0;

        public bool IsDashboardTransferIndeterminate => ShowDashboardProgress
            && HasOpenEndedCloudFileProgress
            && !TryCalculateAggregateRunTransferBytes(out _, out _);

        public string DashboardTransferText
        {
            get
            {
                if (HasOpenEndedCloudFileProgress && !HasActionRequired)
                {
                    int readyCount = _runProgressByPair.Values.Sum(static progress => progress.FilesCompleted);
                    return readyCount > 0 ? FormatReadyCloudItems(readyCount) : RecentOperation;
                }

                return TryCalculateAggregateRunTransferBytes(out long completed, out long total)
                    ? FormatBytes(completed) + " / " + FormatBytes(total)
                    : string.Empty;
            }
        }

        public string DashboardStatusTitle => HasActionRequired
            ? DesktopActionRequiredMessageResolver.GetIssueTitle(ActionRequiredMessage)
            : HeaderStatusText;

        public string DashboardStatusDetails
        {
            get
            {
                if (HasActionRequired)
                {
                    return ActionRequiredMessage;
                }
                if (!HasCurrentWorkProgress)
                {
                    return CurrentProgressText;
                }

                SyncPairRowViewModel[] active = SyncPairs.Where(static row => row.HasCurrentProgress).Take(2).ToArray();
                return active.Length == 1 ? active[0].DisplayName : CurrentWorkProgressTitle;
            }
        }

        public bool ShowDashboardProgress => !HasActionRequired && HasCurrentWorkProgress;

        public string DashboardWorkDetails
        {
            get
            {
                if (!ShowDashboardProgress)
                {
                    return string.Empty;
                }
                if (!IsRunProgressPrimary)
                {
                    return HasCurrentTransfer ? CreateActiveTransferDetails() : string.Empty;
                }

                string summary = CurrentRunProgressDetails;
                if (_runProgressByPair.Count == 1)
                {
                    DesktopRunProgressSnapshot progress = _runProgressByPair.Values.First();
                    summary = IsOpenEndedPlaceholderCreation(progress) && progress.FilesCompleted > 0
                        ? FormatReadyCloudItems(progress.FilesCompleted)
                        : progress.CurrentPath;
                }
                return CreateHeaderDetails(summary, CurrentWorkProgressSecondaryDetails);
            }
        }

        public string DashboardHeaderDetails
        {
            get
            {
                if (!HasActionRequired)
                {
                    return CurrentWorkProgressHeaderDetails;
                }

                DesktopTransferProgressSnapshot[] transfers = _transferProgressByKey.Values
                    .Where(static transfer => IsRunTransferDirection(transfer.Direction))
                    .ToArray();
                return transfers.Length == 0
                    ? string.Empty
                    : CreateAggregateTransferDetails(transfers, includeEstimatedTimeRemaining: true);
            }
        }

        private void RaiseDashboardStatusProperties()
        {
            OnPropertyChanged(nameof(DashboardTransferValue));
            OnPropertyChanged(nameof(IsDashboardTransferIndeterminate));
            OnPropertyChanged(nameof(DashboardTransferText));
            OnPropertyChanged(nameof(RecentOperation));
            OnPropertyChanged(nameof(RecentProgressName));
            OnPropertyChanged(nameof(RecentProgressDetails));
            OnPropertyChanged(nameof(ShowDashboardStatus));
            OnPropertyChanged(nameof(DashboardStatusTitle));
            OnPropertyChanged(nameof(DashboardStatusDetails));
            OnPropertyChanged(nameof(ShowDashboardProgress));
            OnPropertyChanged(nameof(DashboardHeaderDetails));
            OnPropertyChanged(nameof(DashboardWorkDetails));
        }
    }
}
