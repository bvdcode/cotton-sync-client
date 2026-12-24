// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.ViewModels
{
    /// <summary>
    /// Displays one configured synchronization pair.
    /// </summary>
    internal class SyncPairRowViewModel : ViewModelBase
    {
        private string _displayName = string.Empty;
        private string _editableDisplayName = string.Empty;
        private long? _changeCursor;
        private string _currentOperation = string.Empty;
        private double _currentProgressValue;
        private bool _hasCurrentProgress;
        private bool _isEnabled = true;
        private bool _isEditorVisible;
        private bool _isCurrentProgressIndeterminate;
        private DateTime? _lastSyncedAtUtc;
        private string? _lastError;
        private string _localPath = string.Empty;
        private SyncPairMode _mode = SyncPairMode.FullMirror;
        private Guid? _remoteRootNodeId;
        private string _remotePath = string.Empty;
        private string _status = string.Empty;

        public Guid Id { get; set; }

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (SetProperty(ref _isEnabled, value))
                {
                    OnPropertyChanged(nameof(ToggleEnabledLabel));
                    OnPropertyChanged(nameof(ToggleEnabledShortLabel));
                    OnPropertyChanged(nameof(IsDisabled));
                    OnPropertyChanged(nameof(IsStatusIndicatorVisible));
                    OnPropertyChanged(nameof(IsStatusActive));
                    OnPropertyChanged(nameof(StatusIndicatorToolTip));
                }
            }
        }

        public bool IsDisabled => !IsEnabled;

        public string ToggleEnabledLabel => IsEnabled ? "Disable sync folder" : "Enable sync folder";

        public string ToggleEnabledShortLabel => IsEnabled ? "Disable" : "Enable";

        public bool IsEditorVisible
        {
            get => _isEditorVisible;
            set => SetProperty(ref _isEditorVisible, value);
        }

        public string DisplayName
        {
            get => _displayName;
            set => SetProperty(ref _displayName, value);
        }

        public string CurrentOperation
        {
            get => _currentOperation;
            set
            {
                if (SetProperty(ref _currentOperation, value))
                {
                    OnPropertyChanged(nameof(HasCurrentOperation));
                    OnPropertyChanged(nameof(CurrentProgressAutomationName));
                }
            }
        }

        public bool HasCurrentOperation => !string.IsNullOrWhiteSpace(CurrentOperation);

        public string DisplayStatus
        {
            get
            {
                string status = Status.Trim();
                if (status is "Scanning" or "Syncing" && !string.IsNullOrWhiteSpace(LastError))
                {
                    return "Error";
                }

                return IsDecorativeIdleStatus(status) ? string.Empty : status;
            }
        }

        public bool HasDisplayStatus => !string.IsNullOrWhiteSpace(DisplayStatus);

        public bool IsStatusIndicatorVisible => IsEnabled || HasDisplayStatus;

        public string StatusIndicatorToolTip => HasDisplayStatus ? DisplayStatus : "Sync enabled";

        public bool IsStatusActive =>
            (IsEnabled && !HasDisplayStatus)
            || string.Equals(DisplayStatus, "Scanning", StringComparison.Ordinal)
            || string.Equals(DisplayStatus, "Syncing", StringComparison.Ordinal)
            || string.Equals(DisplayStatus, "Sync requested", StringComparison.Ordinal);

        public bool IsStatusPaused =>
            string.Equals(DisplayStatus, "Paused", StringComparison.Ordinal)
            || string.Equals(DisplayStatus, "Pausing", StringComparison.Ordinal);

        public bool IsStatusOffline => string.Equals(DisplayStatus, "Offline", StringComparison.Ordinal);

        public bool IsStatusWaiting => string.Equals(DisplayStatus, "Waiting", StringComparison.Ordinal);

        public bool IsStatusAttention =>
            string.Equals(DisplayStatus, "Error", StringComparison.Ordinal)
            || string.Equals(DisplayStatus, "Conflict", StringComparison.Ordinal);

        public bool HasCurrentProgress
        {
            get => _hasCurrentProgress;
            set => SetProperty(ref _hasCurrentProgress, value);
        }

        public double CurrentProgressValue
        {
            get => _currentProgressValue;
            set => SetProperty(ref _currentProgressValue, value);
        }

        public bool IsCurrentProgressIndeterminate
        {
            get => _isCurrentProgressIndeterminate;
            set
            {
                if (SetProperty(ref _isCurrentProgressIndeterminate, value))
                {
                    OnPropertyChanged(nameof(CurrentProgressAutomationName));
                }
            }
        }

        internal const string OpenEndedProgressName = "Open-ended cloud file progress";

        public string CurrentProgressAutomationName =>
            IsCurrentProgressIndeterminate
            && IsWindowsVirtualFilesMode
            && string.Equals(CurrentOperation, "Preparing cloud files", StringComparison.Ordinal)
                ? OpenEndedProgressName
                : "Folder sync progress";

        public string EditableDisplayName
        {
            get => _editableDisplayName;
            set => SetProperty(ref _editableDisplayName, value);
        }

        public string LocalPath
        {
            get => _localPath;
            set => SetProperty(ref _localPath, value);
        }

        public SyncPairMode Mode
        {
            get => _mode;
            set
            {
                if (SetProperty(ref _mode, value))
                {
                    OnPropertyChanged(nameof(ModeLabel));
                    OnPropertyChanged(nameof(IsWindowsVirtualFilesMode));
                    OnPropertyChanged(nameof(IsFullMirrorMode));
                    OnPropertyChanged(nameof(CurrentProgressAutomationName));
                }
            }
        }

        public bool IsWindowsVirtualFilesMode => Mode == SyncPairMode.WindowsVirtualFiles;

        public bool IsFullMirrorMode => Mode == SyncPairMode.FullMirror;

        public string ModeLabel => Mode switch
        {
            SyncPairMode.WindowsVirtualFiles => VirtualFileUserFacingCopy.WindowsVirtualFilesModeLabel,
            _ => VirtualFileUserFacingCopy.FullMirrorModeLabel,
        };

        public DateTime? LastSyncedAtUtc
        {
            get => _lastSyncedAtUtc;
            set => SetProperty(ref _lastSyncedAtUtc, value);
        }

        public long? ChangeCursor
        {
            get => _changeCursor;
            set => SetProperty(ref _changeCursor, value);
        }

        public string? LastError
        {
            get => _lastError;
            set
            {
                if (SetProperty(ref _lastError, value))
                {
                    OnPropertyChanged(nameof(DisplayStatus));
                    OnPropertyChanged(nameof(HasDisplayStatus));
                    OnPropertyChanged(nameof(IsStatusIndicatorVisible));
                    OnPropertyChanged(nameof(IsStatusActive));
                    OnPropertyChanged(nameof(IsStatusAttention));
                    OnPropertyChanged(nameof(StatusIndicatorToolTip));
                }
            }
        }

        public Guid? RemoteRootNodeId
        {
            get => _remoteRootNodeId;
            set => SetProperty(ref _remoteRootNodeId, value);
        }

        public string RemotePath
        {
            get => _remotePath;
            set
            {
                if (SetProperty(ref _remotePath, value))
                {
                    OnPropertyChanged(nameof(RemotePathLabel));
                    OnPropertyChanged(nameof(HasRemotePathLabel));
                }
            }
        }

        public string RemotePathLabel => string.Equals(RemotePath, "/", StringComparison.Ordinal)
            ? string.Empty
            : RemotePath;

        public bool HasRemotePathLabel => !string.IsNullOrWhiteSpace(RemotePathLabel);

        public string Status
        {
            get => _status;
            set
            {
                if (SetProperty(ref _status, value))
                {
                    OnPropertyChanged(nameof(DisplayStatus));
                    OnPropertyChanged(nameof(HasDisplayStatus));
                    OnPropertyChanged(nameof(IsStatusIndicatorVisible));
                    OnPropertyChanged(nameof(StatusIndicatorToolTip));
                    OnPropertyChanged(nameof(IsStatusActive));
                    OnPropertyChanged(nameof(IsStatusPaused));
                    OnPropertyChanged(nameof(IsStatusOffline));
                    OnPropertyChanged(nameof(IsStatusWaiting));
                    OnPropertyChanged(nameof(IsStatusAttention));
                }
            }
        }

        private static bool IsDecorativeIdleStatus(string status)
        {
            return string.Equals(status, "Idle", StringComparison.OrdinalIgnoreCase);
        }
    }
}
