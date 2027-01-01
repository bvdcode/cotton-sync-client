// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Auth;
using Cotton.Nodes;
using Cotton.Sdk.Auth;
using Cotton.Sdk.Nodes;
using Cotton.Sdk.Sync;
using Cotton.Sync.App.Activities;
using Cotton.Sync.App.Auth;
using Cotton.Sync.App.Continuous;
using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Platform;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.RemoteChanges;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.ShellIntegration;
using Cotton.Sync.App.Status;
using Cotton.Sync.App.Supervision;
using Cotton.Sync.App.SyncApplication;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Auth;
using Cotton.Sync.Desktop.Composition;
using Cotton.Sync.Desktop.Diagnostics;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Desktop.Shell;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Cotton.Sync.Desktop.Startup
{
    internal static partial class DesktopWindowsVirtualFilesSmokeRunner
    {
        private static SyncApplicationService CreateDesktopRootLifecycleApplication(
            ISyncPairSettingsStore pairStore,
            ISyncStateStore stateStore,
            IWindowsCloudFilesAdapter cloudFiles,
            IWindowsCloudFilesCallbackHandler callbackHandler,
            ISyncPairWork pairWork,
            InMemoryAppStatusPublisher statusPublisher,
            IWindowsCloudFilesDiagnostics diagnostics)
        {
            SyncPairRunnerFactory runnerFactory = new(pairWork);
            SyncSupervisor supervisor = new(pairStore, runnerFactory, statusPublisher);
            WindowsCloudFilesSyncRootConnectionCoordinator connectionCoordinator = new(
                pairStore,
                cloudFiles,
                callbackHandler,
                stateStore);
            return new SyncApplicationService(
                pairStore,
                NoopSyncPairPrerequisiteValidator.Instance,
                new NoopAppPreferencesStore(),
                NoopAuthFlow.Instance,
                NoopAppCodeBrowserAuthFlow.Instance,
                supervisor,
                NoopPlatformCommandService.Instance,
                syncCoreLifecycleComponents: [connectionCoordinator],
                syncStateStore: stateStore,
                validator: new SyncPairSettingsValidator(
                    new SyncPairModeCapabilitySnapshot(true, "Windows Cloud Files API is available.")),
                syncPairDeletionHandler: new WindowsCloudFilesSyncPairDeletionHandler(
                    cloudFiles,
                    diagnostics: diagnostics,
                    syncStateStore: stateStore));
        }
    }
}
