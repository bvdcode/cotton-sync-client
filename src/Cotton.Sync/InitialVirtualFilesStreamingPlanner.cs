// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Microsoft.Extensions.Logging;

namespace Cotton.Sync
{
    internal class InitialVirtualFilesStreamingPlanner(
        IRemoteTreeStreamingCrawler? remoteStreamingCrawler,
        IRemoteFilePlaceholderWriter? placeholderWriter,
        ISyncStateStore stateStore,
        ILocalFileMetadataPathLookupScanner? localPathScanner,
        SyncTreeScanner treeScanner,
        ILogger logger)
    {
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        public bool CanRun(SyncPair syncPair, SyncRunOptions options)
        {
            return syncPair.MaterializationMode == SyncPairMaterializationMode.WindowsVirtualFiles
                && options.Scope.IsFull
                && options.AllowInitialVirtualFilesStreaming
                && !options.RemoteChanges.ContainsDeletes
                && remoteStreamingCrawler is not null
                && placeholderWriter is not null;
        }

        public async Task<InitialVirtualFilesStreamingPlan?> CreatePlanAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            CancellationToken cancellationToken)
        {
            if (!CanRun(syncPair, options))
            {
                return null;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            InitialVirtualFilesStateFirstInspection inspection = new InitialVirtualFilesStateFirstInspection();
            await foreach (SyncStateEntry entry in stateStore
                               .LoadPairEntriesAsync(syncPair.SyncPairId, cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (SyncPathIgnoreRules.ShouldIgnore(entry.RelativePath))
                {
                    await stateStore.DeleteAsync(syncPair.SyncPairId, entry.RelativePath, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                string? issue = inspection.Add(entry);
                if (issue is not null)
                {
                    LogStateFirstPlanSkipped(syncPair, inspection, stopwatch, issue);
                    return null;
                }
            }

            if (inspection.EntriesSeen == 0 || options.InspectLocalTreeBeforeStreaming)
            {
                return await CreatePlanFromLocalTreeAsync(syncPair, inspection, stopwatch, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (localPathScanner is null)
            {
                LogStateFirstPlanSkipped(syncPair, inspection, stopwatch, "local path metadata lookup is unavailable");
                return null;
            }

            LocalTreeLookupSnapshot localStateLookups = await localPathScanner
                .ScanPathMetadataLookupsAsync(
                    syncPair.LocalRootPath,
                    inspection.StateRelativePaths,
                    progress: null,
                    includeDirectoryDescendants: false,
                    cancellationToken)
                .ConfigureAwait(false);
            string? incompatibility = inspection.FindLocalIncompatibility(localStateLookups);
            if (incompatibility is not null)
            {
                LogStateFirstPlanSkipped(syncPair, inspection, stopwatch, incompatibility);
                return null;
            }

            stopwatch.Stop();
            logger.LogInformation(
                "Loaded Windows virtual-files state-first resume plan for pair {SyncPairId} with {DirectoryStateCount} directories and {FileStateCount} files ({OnlineOnlyFileStateCount} online-only, {MaterializedFileStateCount} materialized) in {ElapsedMilliseconds} ms without scanning the local placeholder tree.",
                syncPair.SyncPairId,
                inspection.DirectoryEntries,
                inspection.FileEntries,
                inspection.OnlineOnlyFileEntries,
                inspection.MaterializedFileEntries,
                stopwatch.ElapsedMilliseconds);
            return new InitialVirtualFilesStreamingPlan(
                SkipCurrentPlaceholders: true,
                CurrentPlaceholderBaselineByPath: inspection.FileBaselineByPath,
                CurrentLocalFilesByPath: localStateLookups.FilesByPath,
                AdoptableUntrackedPlaceholderByPath: new Dictionary<string, LocalFileSnapshot>(PathComparer));
        }

        private void LogStateFirstPlanSkipped(
            SyncPair syncPair,
            InitialVirtualFilesStateFirstInspection inspection,
            Stopwatch stopwatch,
            string reason)
        {
            stopwatch.Stop();
            logger.LogInformation(
                "Skipping Windows virtual-files state-first resume plan for pair {SyncPairId}: {Reason}. Entries seen={EntryStateCount}, directories={DirectoryStateCount}, files={FileStateCount}, online-only files={OnlineOnlyFileStateCount}, materialized files={MaterializedFileStateCount}, elapsed={ElapsedMilliseconds} ms.",
                syncPair.SyncPairId,
                reason,
                inspection.EntriesSeen,
                inspection.DirectoryEntries,
                inspection.FileEntries,
                inspection.OnlineOnlyFileEntries,
                inspection.MaterializedFileEntries,
                stopwatch.ElapsedMilliseconds);
        }

        private async Task<InitialVirtualFilesStreamingPlan?> CreatePlanFromLocalTreeAsync(
            SyncPair syncPair,
            InitialVirtualFilesStateFirstInspection inspection,
            Stopwatch stopwatch,
            CancellationToken cancellationToken)
        {
            LocalTreeLookupSnapshot localTree = await ScanLocalTreeAsync(syncPair, cancellationToken).ConfigureAwait(false);
            Dictionary<string, LocalFileSnapshot> adoptablePlaceholderByPath = new(PathComparer);
            string? incompatibility = inspection.FindLocalIncompatibility(localTree)
                ?? inspection.FindUntrackedLocalContent(localTree, adoptablePlaceholderByPath);
            if (incompatibility is not null)
            {
                LogStateFirstPlanSkipped(syncPair, inspection, stopwatch, incompatibility);
                return null;
            }

            stopwatch.Stop();
            logger.LogInformation(
                "Matched the local tree with persisted Windows virtual-files state for pair {SyncPairId}: {DirectoryStateCount} directories, {FileStateCount} files, {AdoptablePlaceholderCount} untracked placeholders in {ElapsedMilliseconds} ms.",
                syncPair.SyncPairId,
                inspection.DirectoryEntries,
                inspection.FileEntries,
                adoptablePlaceholderByPath.Count,
                stopwatch.ElapsedMilliseconds);
            return new InitialVirtualFilesStreamingPlan(
                SkipCurrentPlaceholders: localTree.DirectoriesByPath.Count > 0 || localTree.FilesByPath.Count > 0,
                CurrentPlaceholderBaselineByPath: inspection.FileBaselineByPath,
                CurrentLocalFilesByPath: localTree.FilesByPath,
                AdoptableUntrackedPlaceholderByPath: adoptablePlaceholderByPath);
        }

        private async Task<LocalTreeLookupSnapshot> ScanLocalTreeAsync(
            SyncPair syncPair,
            CancellationToken cancellationToken)
        {
            LocalTreeLookupSnapshot? lookups = await treeScanner.ScanLocalTreeLookupsAsync(
                    syncPair.LocalRootPath,
                    progress: null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (lookups is not null)
            {
                return lookups;
            }

            LocalTreeSnapshot tree = await treeScanner.ScanLocalTreeAsync(
                    syncPair.LocalRootPath,
                    progress: null,
                    cancellationToken)
                .ConfigureAwait(false);
            lookups = new LocalTreeLookupSnapshot();
            foreach (LocalDirectorySnapshot directory in tree.Directories)
            {
                SyncPathLookup.Add(lookups.DirectoriesByPath, directory, static item => item.RelativePath);
            }

            foreach (LocalFileSnapshot file in tree.Files)
            {
                SyncPathLookup.Add(lookups.FilesByPath, file, static item => item.RelativePath);
            }

            return lookups;
        }
    }
}
