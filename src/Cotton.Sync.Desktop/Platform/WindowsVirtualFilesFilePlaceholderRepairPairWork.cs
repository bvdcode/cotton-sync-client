// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.State;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsVirtualFilesFilePlaceholderRepairPairWork(
        ISyncPairWork inner,
        ISyncStateStore stateStore,
        IWindowsCloudFilesAdapter cloudFiles,
        ILocalChangeSuppression? localChangeSuppression = null,
        IWindowsCloudFilesDiagnostics? diagnostics = null,
        IAppRunProgressPublisher? runProgressPublisher = null) : ISyncPairWork
    {
        private const int ProgressInterval = 512;

        private readonly ISyncPairWork _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        private readonly ISyncStateStore _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        private readonly IWindowsCloudFilesAdapter _cloudFiles = cloudFiles ?? throw new ArgumentNullException(nameof(cloudFiles));
        private readonly ILocalChangeSuppression? _localChangeSuppression = localChangeSuppression;
        private readonly IWindowsCloudFilesDiagnostics _diagnostics = diagnostics ?? WindowsCloudFilesDiagnostics.Shared;
        private readonly IAppRunProgressPublisher? _runProgressPublisher = runProgressPublisher;

        public Task RunOnceAsync(
            SyncPairSettings syncPair,
            CancellationToken cancellationToken = default)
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
            IReadOnlyCollection<string>? initialPopulationRepairPaths =
                await CaptureInitialPopulationRepairPathsAsync(syncPair, request, cancellationToken)
                    .ConfigureAwait(false);
            await _inner.RunOnceAsync(syncPair, request, cancellationToken).ConfigureAwait(false);
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles || !request.IsFull)
            {
                return;
            }

            if (initialPopulationRepairPaths is { Count: 0 })
            {
                return;
            }

            await RepairTrackedFilePlaceholdersAsync(
                    syncPair,
                    request,
                    initialPopulationRepairPaths,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        private async Task<IReadOnlyCollection<string>?> CaptureInitialPopulationRepairPathsAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            if (syncPair.Mode != SyncPairMode.WindowsVirtualFiles
                || !request.IsFull
                || (request.Causes & SyncRunCause.InitialPopulation) == SyncRunCause.None)
            {
                return null;
            }

            List<string> paths = new List<string>();
            await foreach (SyncStateEntry entry in _stateStore
                               .LoadPairEntriesAsync(syncPair.Id.ToString("D"), cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                if (IsTrackedPlaceholderFile(entry))
                {
                    paths.Add(entry.RelativePath);
                }
            }

            return paths;
        }

        private async Task RepairTrackedFilePlaceholdersAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            IReadOnlyCollection<string>? repairPaths,
            CancellationToken cancellationToken)
        {
            FilePlaceholderRepairStatistics statistics = new();
            PublishProgress(syncPair.Id, request, statistics.StartedAt, 0, null, isCompleted: false);

            try
            {
                using IDisposable? burst = _localChangeSuppression?.SuppressProviderWriteBurst(
                    syncPair.Id,
                    syncPair.LocalRootPath);
                await RepairTrackedEntriesAsync(
                        syncPair,
                        request,
                        statistics,
                        repairPaths,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                CompleteRepair(syncPair, request, statistics, "failed", GetNativeHResult(exception));
                throw;
            }

            CompleteRepair(syncPair, request, statistics, "completed");
        }

        private async Task RepairTrackedEntriesAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            FilePlaceholderRepairStatistics statistics,
            IReadOnlyCollection<string>? repairPaths,
            CancellationToken cancellationToken)
        {
            IAsyncEnumerable<SyncStateEntry> entries = repairPaths is null
                ? _stateStore.LoadPairEntriesAsync(syncPair.Id.ToString("D"), cancellationToken)
                : _stateStore.LoadEntriesByPathKeysAsync(
                    syncPair.Id.ToString("D"),
                    repairPaths,
                    cancellationToken);
            IWindowsCloudFilesPlaceholderReader placeholders = _cloudFiles.CreatePlaceholderReader(syncPair);
            await foreach (SyncStateEntry entry in entries
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsTrackedPlaceholderFile(entry))
                {
                    continue;
                }

                statistics.RecordCandidate();
                bool inspectedPlaceholder = RepairTrackedEntry(syncPair, entry, placeholders, statistics);
                if (inspectedPlaceholder && statistics.CandidateCount % ProgressInterval == 0)
                {
                    PublishProgress(
                        syncPair.Id,
                        request,
                        statistics.StartedAt,
                        statistics.CandidateCount,
                        totalCount: null,
                        isCompleted: false);
                }
            }
        }

        private bool RepairTrackedEntry(
            SyncPairSettings syncPair,
            SyncStateEntry entry,
            IWindowsCloudFilesPlaceholderReader placeholders,
            FilePlaceholderRepairStatistics statistics)
        {
            string relativePath = SyncPath.Normalize(entry.RelativePath);
            if (!File.Exists(GetFullPath(syncPair.LocalRootPath, relativePath)))
            {
                statistics.RecordMissing();
                return false;
            }

            WindowsCloudFilesPlaceholderState? state = TryGetPlaceholderState(placeholders, relativePath);
            if (!state.HasValue)
            {
                statistics.RecordMissing();
                return false;
            }

            if (state.Value == WindowsCloudFilesPlaceholderState.Invalid
                || !state.Value.HasFlag(WindowsCloudFilesPlaceholderState.Placeholder))
            {
                statistics.RecordNonPlaceholder();
                return true;
            }

            bool isInSync = state.Value.HasFlag(WindowsCloudFilesPlaceholderState.InSync);
            bool repaired = false;
            if (isInSync)
            {
                byte[] nativeIdentity = placeholders.GetIdentity(relativePath);
                if (!nativeIdentity.AsSpan().SequenceEqual(entry.PlaceholderIdentity))
                {
                    _localChangeSuppression?.SuppressProviderWrite(
                        syncPair.Id,
                        syncPair.LocalRootPath,
                        relativePath);
                    _cloudFiles.UpdatePlaceholderIdentity(
                        syncPair,
                        relativePath,
                        entry.PlaceholderIdentity!);
                    repaired = true;
                }
            }
            else
            {
                _localChangeSuppression?.SuppressProviderWrite(
                    syncPair.Id,
                    syncPair.LocalRootPath,
                    relativePath);
                _cloudFiles.SetInSyncState(syncPair, relativePath);
                repaired = true;
            }

            if (repaired)
            {
                statistics.RecordRepaired();
            }

            return true;
        }

        private static WindowsCloudFilesPlaceholderState? TryGetPlaceholderState(
            IWindowsCloudFilesPlaceholderReader placeholders,
            string relativePath)
        {
            try
            {
                return placeholders.GetState(relativePath);
            }
            catch (WindowsCloudFilesNativeException exception) when (exception.IsMissingPath)
            {
                return null;
            }
        }

        private void CompleteRepair(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            FilePlaceholderRepairStatistics statistics,
            string status,
            int? hResult = null)
        {
            statistics.Stop();
            PublishProgress(
                syncPair.Id,
                request,
                statistics.StartedAt,
                statistics.CandidateCount,
                statistics.CandidateCount,
                isCompleted: true);
            RecordSummary(
                syncPair,
                status,
                statistics.CandidateCount,
                statistics.RepairedCount,
                statistics.MissingCount,
                statistics.NonPlaceholderCount,
                statistics.ElapsedMilliseconds,
                hResult);
        }

        private static int? GetNativeHResult(Exception exception)
        {
            return exception is WindowsCloudFilesNativeException nativeException
                ? nativeException.HResult
                : null;
        }

        private void PublishProgress(
            Guid syncPairId,
            SyncRunRequest request,
            DateTime startedAtUtc,
            int completedCount,
            int? totalCount,
            bool isCompleted)
        {
            _runProgressPublisher?.Publish(new AppRunProgress(
                syncPairId,
                SyncRunProgressStage.FinalizingCloudFiles,
                completedCount,
                totalCount,
                string.Empty,
                startedAtUtc,
                isCompleted,
                DateTime.UtcNow,
                causes: request.Causes,
                isFull: request.IsFull,
                requestedPathCount: 0));
        }

        private void RecordSummary(
            SyncPairSettings syncPair,
            string status,
            int candidateCount,
            int repairedCount,
            int missingCount,
            int nonPlaceholderCount,
            long elapsedMilliseconds,
            int? hResult = null)
        {
            _diagnostics.Record(
                "repair-file-placeholder-in-sync",
                status,
                syncPair.Id.ToString("D"),
                syncPair.LocalRootPath,
                null,
                $"Tracked placeholder candidates={candidateCount}; repaired={repairedCount}; missing={missingCount}; non-placeholders={nonPlaceholderCount}; elapsed={elapsedMilliseconds} ms.",
                hResult);
        }

        private static bool IsTrackedPlaceholderFile(SyncStateEntry entry)
        {
            return entry.Kind == SyncEntryKind.File
                && !string.IsNullOrWhiteSpace(entry.RelativePath)
                && entry.PlaceholderIdentity is { Length: > 0 };
        }

        private static string GetFullPath(string localRootPath, string relativePath)
        {
            return Path.Combine(
                localRootPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
