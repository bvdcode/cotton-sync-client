// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Shell
{
    internal class DesktopWindowLifecyclePolicy(bool startMinimizedToTray, bool canHideToTray)
    {
        private bool _canHideToTray = canHideToTray;
        private readonly bool _startMinimizedToTray = startMinimizedToTray && canHideToTray;
        private bool _hasExplicitShowRequest;
        private bool _isQuitRequested;

        public bool ShouldHideAfterStartup()
        {
            return _startMinimizedToTray && !_hasExplicitShowRequest;
        }

        public void SetTrayAvailability(bool available)
        {
            _canHideToTray = available;
        }

        public void RequestShow()
        {
            _hasExplicitShowRequest = true;
        }

        public DesktopWindowCloseAction ResolveCloseAction()
        {
            return _isQuitRequested || !_canHideToTray
                ? DesktopWindowCloseAction.Close
                : DesktopWindowCloseAction.HideToTray;
        }

        public void RequestQuit()
        {
            _isQuitRequested = true;
        }
    }
}
