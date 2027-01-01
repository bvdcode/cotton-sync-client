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
    internal partial class WindowsVirtualFilesDehydrationPairWork
    {
        private async Task RecoverPersistedAvailabilityAsync(
            SyncPairSettings syncPair,
            CancellationToken cancellationToken,
            bool recoverPinnedFiles = true)
        {
            using IDisposable? providerWriteBurst = _localChangeSuppression?
                .SuppressProviderWriteBurst(syncPair.Id, syncPair.LocalRootPath);
            List<SyncStateEntry> hydratedEntries = new(AvailabilityStateWriteBatchSize);
            Dictionary<string, SyncStateEntry> directoryEntries = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> completedDirectoryKeys = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> pendingDirectoryKeys = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> failedDirectoryKeys = new(StringComparer.OrdinalIgnoreCase);
            Func<string, bool> mayBePinned = _createPinnedFileFilter();
            int hydratedFiles = 0;
            int alreadyHydratedFiles = 0;

            await foreach (SyncStateEntry entry in _stateStore
                               .LoadPairEntriesAsync(syncPair.Id.ToString("D"), cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                if (!recoverPinnedFiles && entry.PlaceholderHydrationState != SyncPlaceholderHydrationState.Hydrated)
                {
                    continue;
                }

                WindowsVirtualFilesAvailabilityRecoveryOutcome outcome;
                try
                {
                    outcome = await RecoverPersistedAvailabilityEntryAsync(
                                syncPair,
                                entry,
                                hydratedEntries,
                                directoryEntries,
                                completedDirectoryKeys,
                                pendingDirectoryKeys,
                                mayBePinned,
                                recoverPinnedFiles,
                                cancellationToken)
                            .ConfigureAwait(false);
                }
                catch (Exception exception) when (IsRecoverableAvailabilityFailure(exception))
                {
                    AddAncestorDirectoryKeys(entry.RelativePath, failedDirectoryKeys);
                    RecordAvailabilityRecoverySkipped(syncPair, entry.RelativePath, exception);
                    continue;
                }
                switch (outcome)
                {
                    case WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored:
                    case WindowsVirtualFilesAvailabilityRecoveryOutcome.DirectoryTracked:
                        break;
                    case WindowsVirtualFilesAvailabilityRecoveryOutcome.AlreadyHydrated:
                        alreadyHydratedFiles++;
                        break;
                    case WindowsVirtualFilesAvailabilityRecoveryOutcome.Hydrated:
                        hydratedFiles++;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unsupported recovery outcome.");
                }

                if (hydratedEntries.Count >= AvailabilityStateWriteBatchSize)
                {
                    await FlushAvailabilityStateAsync(hydratedEntries, cancellationToken).ConfigureAwait(false);
                }
            }

            await FlushAvailabilityStateAsync(hydratedEntries, cancellationToken).ConfigureAwait(false);
            int completedDirectories = await CompleteRecoveredDirectoriesAsync(
                syncPair,
                directoryEntries,
                completedDirectoryKeys,
                failedDirectoryKeys,
                cancellationToken).ConfigureAwait(false);
            RecordAvailabilityRecoveryCompleted(
                syncPair,
                hydratedFiles,
                alreadyHydratedFiles,
                completedDirectories);
        }

        private async Task<WindowsVirtualFilesAvailabilityRecoveryOutcome> RecoverPersistedAvailabilityEntryAsync(
            SyncPairSettings syncPair,
            SyncStateEntry entry,
            ICollection<SyncStateEntry> hydratedEntries,
            IDictionary<string, SyncStateEntry> directoryEntries,
            ISet<string> completedDirectoryKeys,
            ISet<string> pendingDirectoryKeys,
            Func<string, bool> mayBePinned,
            bool recoverPinnedFiles,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SyncPathIgnoreRules.ShouldIgnore(entry.RelativePath))
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            if (entry.Kind == SyncEntryKind.Directory)
            {
                return await RecoverAvailabilityDirectoryAsync(syncPair, entry, directoryEntries, recoverPinnedFiles, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!IsTrackedVirtualFile(entry))
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            string filePath = ResolveFullPath(syncPair.LocalRootPath, entry.RelativePath);
            if (entry.PlaceholderHydrationState != SyncPlaceholderHydrationState.Hydrated && !mayBePinned(filePath))
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            WindowsVirtualFileDiskState? fileState = TryReadDiskState(filePath);
            if (fileState is null)
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            if (await TryCompleteExternalDehydrationAsync(syncPair, entry, fileState, cancellationToken)
                .ConfigureAwait(false)
                || !recoverPinnedFiles
                || !HasRawAttribute(fileState.Attributes, FileAttributePinned))
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            if (IsHydrationComplete(fileState.Attributes, entry.PlaceholderHydrationState))
            {
                AddAncestorDirectoryKeys(entry.RelativePath, completedDirectoryKeys);
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.AlreadyHydrated;
            }

            if (!IsManualAlwaysKeepCandidate(fileState.Attributes, entry.PlaceholderHydrationState)
                && (fileState.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            MarkAncestorDirectoriesPending(syncPair, entry.RelativePath, pendingDirectoryKeys);
            await HydrateTrackedPlaceholderAsync(
                    syncPair,
                    entry.RelativePath,
                    filePath,
                    entry,
                    persistState: false,
                    suppressProviderWrite: true,
                    selectedDirectoryPath: null,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            hydratedEntries.Add(entry);
            AddAncestorDirectoryKeys(entry.RelativePath, completedDirectoryKeys);
            return WindowsVirtualFilesAvailabilityRecoveryOutcome.Hydrated;
        }

        private async Task<WindowsVirtualFilesAvailabilityRecoveryOutcome> RecoverAvailabilityDirectoryAsync(
            SyncPairSettings syncPair, SyncStateEntry entry,
            IDictionary<string, SyncStateEntry> directoryEntries, bool recoverPinnedFiles,
            CancellationToken cancellationToken)
        {
            if (!recoverPinnedFiles)
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            if (await TryHandleManualDirectoryDehydrationAsync(syncPair, entry.RelativePath, cancellationToken)
                .ConfigureAwait(false))
            {
                return WindowsVirtualFilesAvailabilityRecoveryOutcome.Ignored;
            }

            directoryEntries[SyncPath.ToKey(entry.RelativePath)] = entry;
            return WindowsVirtualFilesAvailabilityRecoveryOutcome.DirectoryTracked;
        }

        private async Task FlushAvailabilityStateAsync(
            List<SyncStateEntry> hydratedEntries,
            CancellationToken cancellationToken)
        {
            if (hydratedEntries.Count == 0)
            {
                return;
            }

            await _stateStore.UpsertManyAsync(hydratedEntries, cancellationToken).ConfigureAwait(false);
            hydratedEntries.Clear();
        }

        private async Task<int> CompleteRecoveredDirectoriesAsync(
            SyncPairSettings syncPair,
            IReadOnlyDictionary<string, SyncStateEntry> directoryEntries,
            IEnumerable<string> completedDirectoryKeys,
            ISet<string> failedDirectoryKeys,
            CancellationToken cancellationToken)
        {
            SyncStateEntry[] completedDirectories = completedDirectoryKeys
                .Select(key => directoryEntries.GetValueOrDefault(key))
                .OfType<SyncStateEntry>()
                .OrderByDescending(static entry => GetPathDepth(entry.RelativePath))
                .ToArray();
            int completedCount = 0;
            foreach (SyncStateEntry entry in completedDirectories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (failedDirectoryKeys.Contains(SyncPath.ToKey(entry.RelativePath)))
                {
                    continue;
                }

                try
                {
                    if (await CompleteRecoveredDirectoryAsync(syncPair, entry, cancellationToken).ConfigureAwait(false))
                    {
                        completedCount++;
                        continue;
                    }
                }
                catch (Exception exception) when (WindowsCloudFilesNativeException.IndicatesMissingPath(exception))
                {
                    RecordAvailabilityRecoverySkipped(syncPair, entry.RelativePath, exception);
                }

                AddAncestorDirectoryKeys(entry.RelativePath, failedDirectoryKeys);
            }

            return completedCount;
        }

        private ValueTask<bool> CompleteRecoveredDirectoryAsync(
            SyncPairSettings syncPair, SyncStateEntry entry, CancellationToken cancellationToken)
        {
            WindowsCloudFilesPlaceholderState state = _cloudFiles.GetPlaceholderState(syncPair, entry.RelativePath);
            if (state != WindowsCloudFilesPlaceholderState.Invalid && state.HasFlag(WindowsCloudFilesPlaceholderState.Placeholder))
            {
                _cloudFiles.SetInSyncState(syncPair, entry.RelativePath);
                return ValueTask.FromResult(true);
            }

            _localChangeSuppression?.SuppressProviderDirectoryWrite(syncPair.Id, syncPair.LocalRootPath, entry.RelativePath);
            return _cloudFiles.FinalizeTrackedDirectoryAsync(
                WindowsCloudFilesDirectoryRequestFactory.Create(syncPair, entry, entry.RelativePath),
                _stateStore, cancellationToken);
        }

        private void RecordAvailabilityRecoveryCompleted(
            SyncPairSettings syncPair,
            int hydratedFiles,
            int alreadyHydratedFiles,
            int completedDirectories)
        {
            _diagnostics.Record(
                "manual-always-keep-recovery",
                "completed",
                syncPair.Id.ToString("D"),
                syncPair.LocalRootPath,
                ".",
                "Hydrated "
                + hydratedFiles
                + " persisted pinned files; "
                + alreadyHydratedFiles
                + " were already available; completed "
                + completedDirectories
                + " tracked directories.");
        }

        private void RecordAvailabilityRecoverySkipped(
            SyncPairSettings syncPair,
            string relativePath,
            Exception exception)
        {
            _diagnostics.Record(
                "manual-always-keep-recovery",
                "skipped",
                syncPair.Id.ToString("D"),
                syncPair.LocalRootPath,
                relativePath,
                "Persisted availability recovery yielded to the primary sync: " + exception.Message,
                exception.HResult);
        }

        private static bool IsRecoverableAvailabilityFailure(Exception exception)
        {
            return exception is InvalidOperationException
                or IOException
                or UnauthorizedAccessException
                or WindowsCloudFilesNativeException;
        }
    }
}
