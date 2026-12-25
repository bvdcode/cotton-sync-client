using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;

namespace Cotton.Sync.Desktop
{
    public partial class MainWindow
    {
        private const int TrayWidth = 376;
        private const int TrayHeight = 444;
        private const int TrayGap = 8;
        private Window? _trayPanel;
        private long _lastTrayDismissal;

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out System.Drawing.Point point);

        internal void SetTrayLifecycleAvailable(bool available)
        {
            _lifecyclePolicy.SetTrayAvailability(available);
            if (!available && !IsVisible)
            {
                ShowShell();
            }
        }

        internal void ToggleTrayPanel()
        {
            if (!OperatingSystem.IsWindows() || !_viewModel.IsDashboardVisible)
            {
                ShowShell();
                return;
            }

            if (_trayPanel?.IsVisible == true)
            {
                _trayPanel.Hide();
                return;
            }
            if (Environment.TickCount64 - _lastTrayDismissal < 200)
            {
                return;
            }

            if (GetCursorPos(out System.Drawing.Point point))
            {
                ShowTrayPanel(new PixelPoint(point.X, point.Y));
            }
        }

        internal static PixelRect GetTrayBounds(PixelRect workArea, PixelPoint anchor, double scale)
        {
            int gap = (int)Math.Round(TrayGap * scale);
            int width = Math.Min((int)Math.Round(TrayWidth * scale), workArea.Width - 2 * gap);
            int height = Math.Min((int)Math.Round(TrayHeight * scale), workArea.Height - 2 * gap);
            int x = Math.Clamp(anchor.X - width / 2, workArea.X + gap, workArea.Right - gap - width);
            int y = anchor.Y < workArea.Y + workArea.Height / 2 ? workArea.Y + gap : workArea.Bottom - gap - height;
            return new PixelRect(x, y, width, height);
        }

        private void PreviewTrayPanel()
        {
            if (Screens.ScreenFromWindow(this) is Screen screen)
            {
                Hide();
                ShowTrayPanel(new PixelPoint(screen.WorkingArea.Right - 1, screen.WorkingArea.Bottom - 1));
            }
        }

        private void ShowTrayPanel(PixelPoint anchor)
        {
            Screen? screen = Screens.ScreenFromPoint(anchor) ?? Screens.Primary;
            if (screen is null)
            {
                return;
            }

            PixelRect bounds = GetTrayBounds(screen.WorkingArea, anchor, screen.Scaling);
            Window panel = _trayPanel ??= CreateTrayPanel();
            panel.Width = bounds.Width / screen.Scaling;
            panel.Height = bounds.Height / screen.Scaling;
            panel.Position = bounds.Position;
            TranslateTransform slide = new(0, anchor.Y < bounds.Y ? -32 : 32)
            {
                Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = TranslateTransform.YProperty,
                        Duration = TimeSpan.FromMilliseconds(160),
                        Easing = new CubicEaseOut(),
                    },
                },
            };
            if (panel.Content is Control content)
            {
                content.RenderTransform = slide;
            }
            panel.Show();
            panel.Activate();
            slide.Y = 0;
        }

        private Window CreateTrayPanel()
        {
            IDataTemplate template = (IDataTemplate)Resources["TrayPanel"]!;
            Window panel = new()
            {
                Title = "Cotton Sync",
                WindowDecorations = WindowDecorations.None,
                WindowStartupLocation = WindowStartupLocation.Manual,
                CanResize = false,
                ShowInTaskbar = false,
                Topmost = true,
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                Background = Brushes.Transparent,
                DataContext = _viewModel,
                Content = template.Build(_viewModel),
            };
            panel.Deactivated += (_, _) =>
            {
                if (panel.IsVisible)
                {
                    _lastTrayDismissal = Environment.TickCount64;
                    panel.Hide();
                }
            };
            panel.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    panel.Hide();
                }
            };
            panel.Closed += (_, _) => _trayPanel = null;
            return panel;
        }

        private void OnTrayCloseClick(object? sender, RoutedEventArgs args) => _trayPanel?.Hide();

        private void OnTrayFoldersClick(object? sender, RoutedEventArgs args)
        {
            ShowShell();
            if (_viewModel.IsSettingsVisible && _viewModel.CloseSettingsCommand.CanExecute(null))
            {
                _viewModel.CloseSettingsCommand.Execute(null);
            }
            _viewModel.ShowFolders();
        }

        private void OnTraySettingsClick(object? sender, RoutedEventArgs args)
        {
            ShowShell();
            if (_viewModel.ShowSettingsCommand.CanExecute(null))
            {
                _viewModel.ShowSettingsCommand.Execute(null);
            }
        }

        private void OnIssueClick(object? sender, RoutedEventArgs args)
        {
            if (_trayPanel?.IsVisible == true)
            {
                OnTrayFoldersClick(sender, args);
                if (_viewModel.ShowDashboardStatus)
                {
                    return;
                }
            }
            _viewModel.ToggleIssueDetails();
        }
    }
}
