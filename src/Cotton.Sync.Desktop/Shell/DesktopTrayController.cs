// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Desktop.ViewModels;

namespace Cotton.Sync.Desktop.Shell
{
    internal class DesktopTrayController : IDisposable
    {
        private readonly Application _application;
        private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
        private readonly MainWindow _window;
        private readonly TrayIcon _trayIcon;
        private NativeMenuItem? _showMenuItem;
        private NativeMenuItem? _openFolderMenuItem;
        private NativeMenuItem? _openWebMenuItem;
        private NativeMenuItem? _pauseResumeMenuItem;
        private NativeMenuItem? _settingsMenuItem;
        private NativeMenuItem? _syncNowMenuItem;
        private NativeMenuItem? _quitMenuItem;
        private Uri _currentIconUri = DesktopTrayIconAssetResolver.Resolve(DesktopTrayStatusKind.SignedOut);
        private ShellViewModel? _viewModel;
        private bool _disposed;

        public DesktopTrayController(Application application, MainWindow window, IClassicDesktopStyleApplicationLifetime lifetime)
        {
            _application = application ?? throw new ArgumentNullException(nameof(application));
            _window = window ?? throw new ArgumentNullException(nameof(window));
            _lifetime = lifetime ?? throw new ArgumentNullException(nameof(lifetime));
            _trayIcon = CreateTrayIcon();
            AttachViewModel(_window.DataContext as ShellViewModel);
            TrayIcon.SetIcons(_application, new TrayIcons { _trayIcon });
        }

        public static bool IsSupportedPlatform => DesktopPlatformCapabilities.IsTrayLifecycleSupported;

        public void SetHostAvailability(bool available)
        {
            if (!_disposed)
            {
                _trayIcon.IsVisible = available;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            AttachViewModel(null);
            TrayIcon.SetIcons(_application, null);
            _trayIcon.Dispose();
        }

        private static WindowIcon LoadIcon(Uri iconUri)
        {
            using Stream stream = AssetLoader.Open(iconUri);
            return new WindowIcon(stream);
        }

        private NativeMenuItem CreateMenuItem(string header, Action action)
        {
            NativeMenuItem item = new(header);
            item.Click += (_, _) => RunOnUiThread(action);
            return item;
        }

        private void RunOnUiThread(Action action)
        {
            if (_disposed)
            {
                return;
            }

            void ExecuteIfActive()
            {
                if (!_disposed)
                {
                    action();
                }
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                ExecuteIfActive();
                return;
            }

            Dispatcher.UIThread.Post(ExecuteIfActive);
        }

        private TrayIcon CreateTrayIcon()
        {
            _showMenuItem = CreateMenuItem("Show", ShowWindow);
            _openFolderMenuItem = CreateMenuItem("Open local folder", () => Execute(commandSource => commandSource.OpenTrayFolderCommand));
            _openWebMenuItem = CreateMenuItem("Open in web", () => Execute(commandSource => commandSource.OpenWebCommand));
            _syncNowMenuItem = CreateMenuItem("Sync now", () => Execute(commandSource => commandSource.SyncNowCommand));
            _pauseResumeMenuItem = CreateMenuItem("Pause", () => Execute(commandSource => commandSource.PauseResumeCommand));
            _settingsMenuItem = CreateMenuItem("Settings", ShowSettings);
            _quitMenuItem = CreateMenuItem("Quit", Quit);
            TrayIcon trayIcon = new()
            {
                Icon = LoadIcon(_currentIconUri),
                ToolTipText = "Cotton Sync",
                IsVisible = DesktopPlatformCapabilities.IsTrayLifecycleSupported,
                Menu = new NativeMenu(),
            };
            trayIcon.Clicked += (_, _) => RunOnUiThread(_window.ToggleTrayPanel);
            return trayIcon;
        }

        private void AttachViewModel(ShellViewModel? viewModel)
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                DetachTrayCommandHandlers(_viewModel);
            }

            _viewModel = viewModel;
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
                AttachTrayCommandHandlers(_viewModel);
            }

            UpdateTrayStatus();
            UpdateTrayActions();
        }

        private void AttachTrayCommandHandlers(ShellViewModel viewModel)
        {
            viewModel.OpenTrayFolderCommand.CanExecuteChanged += OnTrayCommandCanExecuteChanged;
            viewModel.OpenWebCommand.CanExecuteChanged += OnTrayCommandCanExecuteChanged;
            viewModel.SyncNowCommand.CanExecuteChanged += OnTrayCommandCanExecuteChanged;
            viewModel.PauseCommand.CanExecuteChanged += OnTrayCommandCanExecuteChanged;
            viewModel.ResumeCommand.CanExecuteChanged += OnTrayCommandCanExecuteChanged;
            viewModel.ShowSettingsCommand.CanExecuteChanged += OnTrayCommandCanExecuteChanged;
        }

        private void DetachTrayCommandHandlers(ShellViewModel viewModel)
        {
            viewModel.OpenTrayFolderCommand.CanExecuteChanged -= OnTrayCommandCanExecuteChanged;
            viewModel.OpenWebCommand.CanExecuteChanged -= OnTrayCommandCanExecuteChanged;
            viewModel.SyncNowCommand.CanExecuteChanged -= OnTrayCommandCanExecuteChanged;
            viewModel.PauseCommand.CanExecuteChanged -= OnTrayCommandCanExecuteChanged;
            viewModel.ResumeCommand.CanExecuteChanged -= OnTrayCommandCanExecuteChanged;
            viewModel.ShowSettingsCommand.CanExecuteChanged -= OnTrayCommandCanExecuteChanged;
        }

        private void OnTrayCommandCanExecuteChanged(object? sender, EventArgs e)
        {
            RunOnUiThread(UpdateTrayActions);
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ShellViewModel.HeaderStatusText)
                or nameof(ShellViewModel.IsSignedIn)
                or nameof(ShellViewModel.HasStatusAttention)
                or nameof(ShellViewModel.HasCurrentWorkProgress)
                or nameof(ShellViewModel.CurrentWorkProgressTitle)
                or nameof(ShellViewModel.CurrentWorkProgressDetails)
                or nameof(ShellViewModel.CurrentWorkProgressHeaderDetails)
                or nameof(ShellViewModel.CurrentTrayActivityKind))
            {
                RunOnUiThread(UpdateTrayStatus);
            }

            if (e.PropertyName is nameof(ShellViewModel.PauseResumeTrayLabel)
                or nameof(ShellViewModel.PauseResumeCommand)
                or nameof(ShellViewModel.CanSyncNow)
                or nameof(ShellViewModel.CanTogglePauseResumeSync)
                or nameof(ShellViewModel.CanShowPauseResumeTrayAction)
                or nameof(ShellViewModel.CanOpenTrayFolder)
                or nameof(ShellViewModel.TrayOpenFolderLabel))
            {
                RunOnUiThread(UpdateTrayActions);
                return;
            }

            if (e.PropertyName is nameof(ShellViewModel.IsSignedIn)
                or nameof(ShellViewModel.IsBusy))
            {
                RunOnUiThread(UpdateTrayActions);
            }
        }

        private void UpdateTrayStatus()
        {
            if (_disposed)
            {
                return;
            }

            if (_viewModel is null)
            {
                _trayIcon.ToolTipText = "Cotton Sync";
                return;
            }

            DesktopTrayStatus status = DesktopTrayStatusResolver.FromShellState(
                _viewModel.IsSignedIn,
                _viewModel.HeaderStatusText,
                _viewModel.HasStatusAttention,
                _viewModel.HasCurrentWorkProgress,
                _viewModel.CurrentWorkProgressTitle,
                _viewModel.CurrentWorkProgressDetails,
                _viewModel.CurrentWorkProgressHeaderDetails,
                _viewModel.CurrentTrayActivityKind);
            _trayIcon.ToolTipText = status.ToolTipText;
            if (_currentIconUri != status.IconUri)
            {
                _trayIcon.Icon = LoadIcon(status.IconUri);
                _currentIconUri = status.IconUri;
            }
        }

        private void UpdateTrayActions()
        {
            if (_disposed)
            {
                return;
            }

            if (_viewModel is null)
            {
                RebuildTrayMenu(
                    showOpenFolder: false,
                    showOpenWeb: false,
                    showSyncNow: false,
                    showPauseResume: false,
                    showSettings: false);
                return;
            }

            if (_openFolderMenuItem is not null)
            {
                _openFolderMenuItem.Header = _viewModel.TrayOpenFolderLabel;
            }

            if (_pauseResumeMenuItem is not null)
            {
                _pauseResumeMenuItem.Header = _viewModel.PauseResumeTrayLabel;
                _pauseResumeMenuItem.IsEnabled = _viewModel.PauseResumeCommand.CanExecute(null);
            }

            RebuildTrayMenu(
                _viewModel.CanOpenTrayFolder && _viewModel.OpenTrayFolderCommand.CanExecute(null),
                _viewModel.OpenWebCommand.CanExecute(null),
                _viewModel.SyncNowCommand.CanExecute(null),
                _viewModel.CanShowPauseResumeTrayAction,
                _viewModel.ShowSettingsCommand.CanExecute(null));
        }

        private void RebuildTrayMenu(
            bool showOpenFolder,
            bool showOpenWeb,
            bool showSyncNow,
            bool showPauseResume,
            bool showSettings)
        {
            if (_trayIcon.Menu is null)
            {
                _trayIcon.Menu = new NativeMenu();
            }

            _trayIcon.Menu.Items.Clear();
            AddMenuItem(_showMenuItem);
            AddMenuItemIf(showOpenFolder, _openFolderMenuItem);
            AddMenuItemIf(showOpenWeb, _openWebMenuItem);
            AddMenuItemIf(showSyncNow, _syncNowMenuItem);
            AddMenuItemIf(showPauseResume, _pauseResumeMenuItem);
            AddMenuItemIf(showSettings, _settingsMenuItem);
            _trayIcon.Menu.Items.Add(new NativeMenuItemSeparator());
            AddMenuItem(_quitMenuItem);
        }

        private void AddMenuItemIf(bool condition, NativeMenuItem? menuItem)
        {
            if (condition)
            {
                AddMenuItem(menuItem);
            }
        }

        private void AddMenuItem(NativeMenuItem? menuItem)
        {
            if (menuItem is not null)
            {
                _trayIcon.Menu?.Items.Add(menuItem);
            }
        }

        private void Execute(Func<ShellViewModel, AsyncRelayCommand> selectCommand)
        {
            if (_window.DataContext is not ShellViewModel viewModel)
            {
                return;
            }

            AsyncRelayCommand command = selectCommand(viewModel);
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }
        }

        private void Quit()
        {
            _window.RequestQuit();
            _lifetime.Shutdown();
        }

        private void ShowWindow()
        {
            _window.ShowShell();
        }

        private void ShowSettings()
        {
            ShowWindow();
            Execute(commandSource => commandSource.ShowSettingsCommand);
        }
    }
}
