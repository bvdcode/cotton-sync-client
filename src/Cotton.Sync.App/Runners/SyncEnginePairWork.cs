// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Activities;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Local;
using CoreSyncEngine = Cotton.Sync.ISyncEngine;
using CoreSyncPair = Cotton.Sync.SyncPair;
using CoreSyncPairMaterializationMode = Cotton.Sync.SyncPairMaterializationMode;
using CoreSyncRunOptions = Cotton.Sync.SyncRunOptions;
using CoreSyncRunResult = Cotton.Sync.SyncRunResult;
using CoreSyncRunScope = Cotton.Sync.SyncRunScope;

namespace Cotton.Sync.App.Runners
{
    /// <summary>
    /// Runs sync pair work through the headless Cotton sync engine.
    /// </summary>
    public class SyncEnginePairWork(
        CoreSyncEngine syncEngine,
        IAppActivityPublisher? activityPublisher = null,
        IAppTransferProgressPublisher? progressPublisher = null,
        IAppRunProgressPublisher? runProgressPublisher = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null) : ISyncPairWork
    {
        private static readonly TimeSpan BackgroundMinimumLocalUploadAge = TimeSpan.FromSeconds(2);
        private const int MaximumDeferredLocalRetries = 3;
        private readonly IAppActivityPublisher? _activityPublisher = activityPublisher;
        private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync = delayAsync ?? Task.Delay;
        private readonly IAppTransferProgressPublisher? _progressPublisher = progressPublisher;
        private readonly IAppRunProgressPublisher? _runProgressPublisher = runProgressPublisher;
        private readonly CoreSyncEngine _syncEngine = syncEngine ?? throw new ArgumentNullException(nameof(syncEngine));

        /// <inheritdoc />
        public async Task RunOnceAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
        {
            await RunOnceAsync(syncPair, SyncRunRequest.Full, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task RunOnceAsync(SyncPairSettings syncPair, SyncRunRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(syncPair);
            ArgumentNullException.ThrowIfNull(request);
            SyncRunRequest currentRequest = request;
            int deferredRetryCount = 0;
            while (true)
            {
                CoreSyncRunResult result = await RunRequestAsync(syncPair, currentRequest, cancellationToken)
                    .ConfigureAwait(false);
                if (result.RequiresUserAction)
                {
                    if (result.MissingOnlineOnlyPaths is { Count: > 0 } paths)
                    {
                        throw new MissingOnlineOnlyFilesException(paths);
                    }

                    throw new SyncActionRequiredException(CreateActionRequiredMessage(result));
                }

                result.ThrowIfRemoteFailureDeferred();
                if (!result.HasDeferredLocalPaths)
                {
                    return;
                }

                IReadOnlyList<string> deletedPaths = GetDeferredDeletedPaths(currentRequest, result);
                if (deferredRetryCount >= MaximumDeferredLocalRetries)
                {
                    throw new LocalFilesPendingException(
                        result.DeferredLocalPaths[0],
                        SyncRunRequest.ForLocalChangedPaths(
                            result.DeferredLocalPaths, deletedPaths, localRenames: currentRequest.LocalRenames),
                        CreateDeferredLocalFailureMessage(result));
                }

                currentRequest = SyncRunRequest.ForLocalChangedPaths(
                    result.DeferredLocalPaths,
                    deletedPaths,
                    request.Causes | SyncRunCause.LocalChange,
                    currentRequest.LocalRenames).WithRemoteChanges(currentRequest.RemoteChanges);
                deferredRetryCount++;
                await _delayAsync(BackgroundMinimumLocalUploadAge, cancellationToken).ConfigureAwait(false);
            }
        }

        private static IReadOnlyList<string> GetDeferredDeletedPaths(SyncRunRequest request, CoreSyncRunResult result)
        {
            HashSet<string> postponedPaths = new(StringComparer.OrdinalIgnoreCase);
            foreach (string deferredPath in result.DeferredLocalPaths)
            {
                string path = deferredPath;
                while (postponedPaths.Add(path) && path.LastIndexOf('/') is > 0 and int separator)
                {
                    path = path[..separator];
                }
            }

            return request.LocalDeletedPaths.Where(postponedPaths.Contains).ToArray();
        }

        private async Task<CoreSyncRunResult> RunRequestAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            AppRunProgressReporter? runProgressReporter = _runProgressPublisher is null
                ? null
                : new AppRunProgressReporter(syncPair.Id, _runProgressPublisher, request);
            AppTransferProgressReporter? transferProgressReporter = _progressPublisher is null
                ? null
                : new AppTransferProgressReporter(syncPair.Id, _progressPublisher);
            CoreSyncRunOptions? options = CreateOptionsIfRequired(
                syncPair,
                request,
                runProgressReporter,
                transferProgressReporter);
            try
            {
                return await _syncEngine
                    .RunOnceAsync(ToCorePair(syncPair), options, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (LocalFolderMovedException exception)
            {
                SyncRunRequest retry = request.IsFull
                    ? request
                    : request.Merge(SyncRunRequest.ForLocalChangedPaths([exception.RelativePath]));
                throw new LocalFilesPendingException(exception.RelativePath, retry, exception.Message, exception);
            }
            finally
            {
                transferProgressReporter?.Complete();
                runProgressReporter?.Complete();
            }
        }

        private CoreSyncRunOptions? CreateOptionsIfRequired(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            AppRunProgressReporter? runProgressReporter,
            AppTransferProgressReporter? transferProgressReporter)
        {
            if (request.MissingOnlineOnlyPaths.Count > 0)
            {
                return new CoreSyncRunOptions
                {
                    Scope = CoreSyncRunScope.ForMissingOnlineOnlyFiles(request.MissingOnlineOnlyPaths),
                    AllowInitialVirtualFilesStreaming = false,
                    ActivityProgress = _activityPublisher is null ? null : new AppActivityProgressReporter(syncPair.Id, _activityPublisher),
                };
            }

            bool allowInitialVirtualFilesStreaming = CanUseInitialVirtualFilesStreaming(request);
            if (CanUseDefaultOptions(request, allowInitialVirtualFilesStreaming))
            {
                return null;
            }

            return CreateOptions(
                syncPair,
                request,
                runProgressReporter,
                transferProgressReporter,
                allowInitialVirtualFilesStreaming);
        }

        private bool CanUseDefaultOptions(
            SyncRunRequest request,
            bool allowInitialVirtualFilesStreaming)
        {
            return _activityPublisher is null
                && _progressPublisher is null
                && _runProgressPublisher is null
                && request.IsFull
                && request.LocalChangedPaths.Count == 0
                && request.LocalDeletedPaths.Count == 0
                && request.LocalRenames.Count == 0
                && allowInitialVirtualFilesStreaming
                && (request.Causes & SyncRunCause.InitialPopulation) == SyncRunCause.None
                && request.ApprovedRemoteDeletePlan is null
                && request.RemoteChanges.IsEmpty;
        }

        private CoreSyncRunOptions CreateOptions(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            AppRunProgressReporter? runProgressReporter,
            AppTransferProgressReporter? transferProgressReporter,
            bool allowInitialVirtualFilesStreaming)
        {
            bool isInitialPopulation = request.IsFull
                && (request.Causes & SyncRunCause.InitialPopulation) != SyncRunCause.None;
            return new CoreSyncRunOptions
            {
                Scope = request.IsFull
                    ? CoreSyncRunScope.ForFull(
                        request.LocalChangedPaths.Where(static path => path != "."),
                        request.LocalDeletedPaths,
                        request.LocalRenames)
                    : CoreSyncRunScope.ForLocalChangedPaths(request.LocalChangedPaths, request.LocalDeletedPaths, request.LocalRenames),
                MinimumLocalUploadAge = BackgroundMinimumLocalUploadAge,
                ApprovedRemoteDeletePlan = request.ApprovedRemoteDeletePlan,
                RestoreMissingLocalFiles = request.ApprovedRemoteDeletePlan?.RestoreMissingLocalFiles == true,
                RemoteChanges = request.RemoteChanges,
                AllowInitialVirtualFilesStreaming = allowInitialVirtualFilesStreaming,
                InspectLocalTreeBeforeStreaming = isInitialPopulation,
                RestoreUnexpectedlyMissingItems = isInitialPopulation,
                ActivityProgress = _activityPublisher is null ? null : new AppActivityProgressReporter(syncPair.Id, _activityPublisher),
                TransferProgress = transferProgressReporter,
                RunProgress = runProgressReporter,
            };
        }

        private static bool CanUseInitialVirtualFilesStreaming(SyncRunRequest request)
        {
            if (request.LocalChangedPaths.Count != 0)
            {
                return false;
            }

            if ((request.Causes & SyncRunCause.InitialPopulation) != SyncRunCause.None)
            {
                return true;
            }

            const SyncRunCause recoveryReconciliationCauses = SyncRunCause.LocalWatcherError
                | SyncRunCause.LocalChangeOverflow
                | SyncRunCause.LocalRenameRecovery
                | SyncRunCause.RemoteCursorExpired;
            if ((request.Causes & recoveryReconciliationCauses) != SyncRunCause.None)
            {
                return false;
            }

            const SyncRunCause backgroundFullReconciliationCauses = SyncRunCause.RealtimeRemoteChange
                | SyncRunCause.Periodic
                | SyncRunCause.Resume;
            return (request.Causes & backgroundFullReconciliationCauses) == SyncRunCause.None;
        }

        private static CoreSyncPair ToCorePair(SyncPairSettings syncPair)
        {
            return new CoreSyncPair
            {
                SyncPairId = syncPair.Id.ToString("D"),
                LocalRootPath = syncPair.LocalRootPath,
                RemoteRootNodeId = syncPair.RemoteRootNodeId,
                MaterializationMode = ToCoreMaterializationMode(syncPair.Mode),
            };
        }

        private static CoreSyncPairMaterializationMode ToCoreMaterializationMode(SyncPairMode mode)
        {
            return mode switch
            {
                SyncPairMode.WindowsVirtualFiles => CoreSyncPairMaterializationMode.WindowsVirtualFiles,
                SyncPairMode.FullMirror => CoreSyncPairMaterializationMode.FullMirror,
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported synchronization mode."),
            };
        }

        private static string CreateDeferredLocalFailureMessage(CoreSyncRunResult result)
        {
            IEnumerable<string> details = result.DeferredLocalPaths.Take(8).Select(path =>
            {
                SyncActivity? activity = result.Activities.LastOrDefault(activity =>
                    activity.Kind == SyncActivityKind.Skipped
                    && string.Equals(activity.RelativePath, path, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(activity?.Details))
                {
                    return path;
                }

                return path + ": " + activity.Details.Trim();
            });
            return "Local files could not be processed after " + MaximumDeferredLocalRetries
                + " retry passes: " + string.Join("; ", details);
        }

        private static string CreateActionRequiredMessage(CoreSyncRunResult result)
        {
            return string.IsNullOrWhiteSpace(result.ActionRequiredMessage)
                ? "Sync requires your attention before it can continue."
                : result.ActionRequiredMessage.Trim();
        }
    }
}
