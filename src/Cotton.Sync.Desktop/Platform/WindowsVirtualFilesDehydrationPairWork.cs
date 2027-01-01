// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using System.Collections.Concurrent;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsVirtualFilesDehydrationPairWork(
        ISyncPairWork inner,
        ISyncStateStore stateStore,
        IWindowsCloudFilesAdapter cloudFiles,
        IWindowsCloudFilesHydrator hydrator,
        ILocalFileContentHasher? contentHasher = null,
        IWindowsCloudFilesDiagnostics? diagnostics = null,
        Func<string, WindowsVirtualFileDiskState?>? readDiskState = null,
        ILocalChangeSuppression? localChangeSuppression = null,
        IAppRunProgressPublisher? runProgressPublisher = null,
        Func<Func<string, bool>>? createPinnedFileFilter = null) : ISyncPairWork
    {
        private const int AvailabilityStateWriteBatchSize = 128;
        private const int FileAttributePinned = 0x00080000;
        private const int FileAttributeUnpinned = 0x00100000;
        private const int FileAttributeRecallOnDataAccess = 0x00400000;

        private readonly ISyncPairWork _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        private readonly ISyncStateStore _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        private readonly IWindowsCloudFilesAdapter _cloudFiles = cloudFiles ?? throw new ArgumentNullException(nameof(cloudFiles));
        private readonly IWindowsCloudFilesHydrator _hydrator = hydrator ?? throw new ArgumentNullException(nameof(hydrator));
        private readonly ILocalFileContentHasher _contentHasher = contentHasher ?? new LocalFileScanner();
        private readonly IWindowsCloudFilesDiagnostics _diagnostics = diagnostics ?? WindowsCloudFilesDiagnostics.Shared;
        private readonly ILocalChangeSuppression? _localChangeSuppression = localChangeSuppression;
        private readonly IAppRunProgressPublisher? _runProgressPublisher = runProgressPublisher;
        private readonly Func<string, WindowsVirtualFileDiskState?> _readDiskState = readDiskState ?? ReadDiskState;
        private readonly Func<Func<string, bool>> _createPinnedFileFilter = createPinnedFileFilter
            ?? (static () => new WindowsPinnedFileListing().MayBePinned);
        private readonly ConcurrentDictionary<Guid, byte> _availabilityRecoveryCompleted = new();

        public Task RunOnceAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
        {
            return RunOnceAsync(syncPair, SyncRunRequest.Full, cancellationToken);
        }

        public async Task RunOnceAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            ArgumentNullException.ThrowIfNull(request);
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles || request.MissingOnlineOnlyPaths.Count != 0)
            {
                await _inner.RunOnceAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
                return;
            }

            await RecoverAvailabilityIfRequiredAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
            WindowsVirtualFilesAvailabilityRun run = await CreateAvailabilityRunAsync(
                    syncPair,
                    request,
                    cancellationToken)
                .ConfigureAwait(false);
            await ProcessAvailabilityPathsAsync(syncPair, run, cancellationToken).ConfigureAwait(false);
            await RunRemainingSyncAsync(syncPair, run, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (run.DeferredDehydrationPaths.Count > 0)
            {
                throw new SyncActionRequiredException(
                    VirtualFileUserFacingCopy.CreateDehydrationIncompleteMessage(run.DeferredDehydrationPaths));
            }
        }
    }
}
