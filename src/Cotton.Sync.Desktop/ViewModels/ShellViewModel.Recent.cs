using System.Collections.ObjectModel;
using Cotton.Sync.Desktop.Shell;

namespace Cotton.Sync.Desktop.ViewModels
{
    internal partial class ShellViewModel
    {
        private readonly Queue<DesktopActivitySnapshot> _pendingRecent = new();
        private bool _showFolders = true;
        private bool _showIssueDetails;

        public ObservableCollection<ActivityRowViewModel> RecentChanges { get; } = [];

        public bool IsRecentVisible => HasSyncPairs && !_showFolders;

        public bool IsFoldersVisible => !IsRecentVisible;

        public bool ShowDashboardStatus => HasActionRequired && _showIssueDetails;

        internal void ToggleIssueDetails()
        {
            _showIssueDetails = !ShowDashboardStatus && HasActionRequired;
            OnPropertyChanged(nameof(ShowDashboardStatus));
        }

        public string RecentOperation => _runProgressByPair.Count == 1
            ? CreateRunProgressOperation(_runProgressByPair.Values.First())
            : CurrentWorkProgressTitle;

        public string RecentProgressName => HasOpenEndedCloudFileProgress
            ? SyncPairRowViewModel.OpenEndedProgressName
            : CurrentWorkProgressAutomationName;

        public string RecentProgressDetails => HasOpenEndedCloudFileProgress
            ? CurrentWorkProgressAutomationName
            : DashboardWorkDetails;

        public AsyncRelayCommand ToggleFoldersCommand { get; }

        internal void ShowFolders()
        {
            if (IsDashboardChromeVisible && !IsSelectedSyncPairEditorVisible)
            {
                SetFoldersVisible(true);
            }
        }

        private Task ToggleFoldersAsync()
        {
            SetFoldersVisible(IsRecentVisible);
            return Task.CompletedTask;
        }

        private void SetFoldersVisible(bool visible)
        {
            if (_showFolders == visible)
            {
                return;
            }

            _showFolders = visible;
            RaiseDashboardViewProperties();
        }

        private void RaiseDashboardViewProperties()
        {
            OnPropertyChanged(nameof(IsRecentVisible));
            OnPropertyChanged(nameof(IsFoldersVisible));
            OnPropertyChanged(nameof(ShowDashboardStatus));
        }

        private static bool IsFileChange(DesktopActivitySnapshot activity)
        {
            return !string.IsNullOrWhiteSpace(activity.Path)
                && activity.Kind is nameof(SyncActivityKind.Uploaded) or nameof(SyncActivityKind.Downloaded)
                    or nameof(SyncActivityKind.DeletedLocal) or nameof(SyncActivityKind.DeletedRemote)
                    or nameof(SyncActivityKind.Moved) or nameof(SyncActivityKind.Conflict)
                    or nameof(SyncActivityKind.PlaceholderCreated) or nameof(SyncActivityKind.Skipped);
        }

        private void AddRecentChange(DesktopActivitySnapshot activity)
        {
            if (!IsFileChange(activity))
            {
                return;
            }

            DateTime time = DateTime.SpecifyKind(activity.OccurredAtUtc, DateTimeKind.Utc).ToLocalTime();
            RecentChanges.Insert(0, CreateActivityRow(activity.Kind, activity.Path, activity.Details, time));
            if (RecentChanges.Count > MaxActivityRows)
            {
                RecentChanges.RemoveAt(RecentChanges.Count - 1);
            }
        }
    }
}
