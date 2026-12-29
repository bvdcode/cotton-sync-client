// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.SyncDeletePlanner;
using static Cotton.Sync.SyncFileStateEvaluator;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class SyncRunCoordinator(
        SyncTreeScanner treeScanner,
        SyncStateSnapshotLoader stateSnapshotLoader,
        ScopedVirtualFilesDirectoryRenamePlanner scopedDirectoryRenamePlanner,
        RemoteDirectoryDuplicateCoalescer remoteDirectoryDuplicateCoalescer,
        RemoteDirectoryMoveCoordinator remoteDirectoryMoveCoordinator,
        ObservedDirectoryRenameCoordinator observedDirectoryRenameCoordinator,
        SyncDirectoryReconciler directoryReconciler,
        SyncStateFileHashLoader stateFileHashLoader,
        SyncOnlineOnlyPlaceholderMoveCoordinator onlineOnlyPlaceholderMoveCoordinator,
        SyncLocalFileMoveCoordinator localFileMoveCoordinator,
        ScopedVirtualFilesDirectoryDeleteExecutor scopedDirectoryDeleteExecutor,
        SyncDirectoryDeleteReconciler directoryDeleteReconciler,
        ILocalFileSyncWriter localWriter,
        ISyncStateStore stateStore,
        ILogger logger)
    {
        public async Task<SyncRunContext> PrepareAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            DateTime startedAtUtc,
            CancellationToken cancellationToken)
        {
            SyncTreeLookups treeLookups = await treeScanner.ScanAsync(
                    syncPair,
                    options,
                    startedAtUtc,
                    cancellationToken)
                .ConfigureAwait(false);
            (Dictionary<string, SyncStateEntry> directoryStateByPath, Dictionary<string, SyncStateEntry> fileStateByPath) =
                await stateSnapshotLoader.LoadAsync(
                        syncPair.SyncPairId,
                        options,
                        treeLookups,
                        cancellationToken)
                    .ConfigureAwait(false);
            ScopedVirtualFilesDirectoryRenamePlan? scopedDirectoryRename =
                await scopedDirectoryRenamePlanner.ExpandAsync(
                        syncPair,
                        options,
                        treeLookups,
                        directoryStateByPath,
                        fileStateByPath,
                        cancellationToken)
                    .ConfigureAwait(false);
            ValidateSyncTreePathKinds(treeLookups);
            return new SyncRunContext(
                syncPair,
                options,
                new SyncRunResult(),
                treeLookups,
                directoryStateByPath,
                fileStateByPath,
                scopedDirectoryRename,
                startedAtUtc,
                cancellationToken);
        }

        private static void ValidateSyncTreePathKinds(SyncTreeLookups treeLookups)
        {
            ThrowIfPathKindCollisions(
                treeLookups.LocalDirectoriesByPath,
                treeLookups.LocalFilesByPath,
                directory => directory.RelativePath,
                file => file.RelativePath);
            ThrowIfPathKindCollisions(
                treeLookups.RemoteDirectoriesByPath,
                treeLookups.RemoteFilesByPath,
                directory => directory.RelativePath,
                file => file.RelativePath);
        }

        public async Task<IReadOnlyList<string>> ReconcileDirectoriesAsync(SyncRunContext context)
        {
            await observedDirectoryRenameCoordinator.CoalesceAsync(context).ConfigureAwait(false);
            await remoteDirectoryDuplicateCoalescer.CoalesceAsync(context).ConfigureAwait(false);
            await remoteDirectoryMoveCoordinator.CoalesceAsync(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    context.LocalDirectoriesByPath,
                    context.RemoteDirectoriesByPath,
                    context.LocalFilesByPath,
                    context.RemoteFilesByPath,
                    context.DirectoryStateByPath,
                    context.FileStateByPath,
                    context.CancellationToken)
                .ConfigureAwait(false);
            await ResolveLocalDirectoryRemoteFileConflictsAsync(context).ConfigureAwait(false);
            IReadOnlyList<string> directoryPathKeys = BuildDirectoryPathKeys(
                context.LocalDirectoriesByPath.Keys,
                context.RemoteDirectoriesByPath.Keys,
                context.DirectoryStateByPath.Keys);
            SyncRunProgressReporter.ReportRunProgress(
                context.Options,
                SyncRunProgressStage.ReconcilingDirectories,
                0,
                directoryPathKeys.Count,
                null,
                context.StartedAtUtc);
            DirectoryReconciliationContext directoryReconciliation = new(
                context.SyncPair,
                context.Options,
                context.Result,
                directoryPathKeys,
                context.LocalDirectoriesByPath,
                context.RemoteDirectoriesByPath,
                context.DirectoryStateByPath,
                context.TreeLookups.RemoteRootNode,
                context.StartedAtUtc,
                context.CancellationToken);
            await directoryReconciler.ReconcileWithoutBaselineAsync(directoryReconciliation).ConfigureAwait(false);
            return directoryPathKeys;
        }

        private async Task ResolveLocalDirectoryRemoteFileConflictsAsync(SyncRunContext context)
        {
            foreach ((string key, LocalDirectorySnapshot localDirectory) in context.LocalDirectoriesByPath.ToArray())
            {
                if (!context.RemoteFilesByPath.ContainsKey(key))
                {
                    continue;
                }

                string relativePath = localDirectory.RelativePath;
                bool hasLocalEntries = Directory.Exists(localDirectory.FullPath)
                    && Directory.EnumerateFileSystemEntries(localDirectory.FullPath).Any();
                if (hasLocalEntries)
                {
                    string conflictPath = localWriter.CreateConflictRelativePath(
                        context.SyncPair.LocalRootPath,
                        relativePath,
                        DateTime.UtcNow);
                    await localWriter.MoveDirectoryAsync(
                            context.SyncPair.LocalRootPath,
                            relativePath,
                            conflictPath,
                            context.CancellationToken)
                        .ConfigureAwait(false);
                    SyncActivityReporter.Record(
                        context.Result,
                        context.Options,
                        SyncActivityKind.Conflict,
                        relativePath,
                        "Local folder was preserved as " + conflictPath + " before applying the remote file.");
                }
                else
                {
                    await localWriter.DeleteDirectoryAsync(
                            context.SyncPair.LocalRootPath,
                            relativePath,
                            context.CancellationToken)
                        .ConfigureAwait(false);
                }

                RemovePathSubtree(context.LocalDirectoriesByPath, key);
                RemovePathSubtree(context.LocalFilesByPath, key);
                RemovePathSubtree(context.DirectoryStateByPath, key);
                RemovePathSubtree(context.FileStateByPath, key);
                await stateStore.DeleteByPathPrefixAsync(
                        context.SyncPair.SyncPairId,
                        relativePath,
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }
        }

        private static void RemovePathSubtree<T>(IDictionary<string, T> entries, string directoryKey)
        {
            foreach (string key in entries.Keys
                         .Where(key => IsSameOrDescendantPathKey(key, directoryKey))
                         .ToArray())
            {
                entries.Remove(key);
            }
        }

        public async Task<SyncDeletePlan> BuildDeletePlanAsync(SyncRunContext context)
        {
            await stateFileHashLoader.LoadAsync(
                    context.LocalFilesByPath,
                    context.FileStateByPath,
                    context.Options,
                    context.Result,
                    context.StartedAtUtc,
                    context.CancellationToken)
                .ConfigureAwait(false);
            await onlineOnlyPlaceholderMoveCoordinator.CoalesceAsync(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    context.LocalFilesByPath,
                    context.RemoteFilesByPath,
                    context.FileStateByPath,
                    context.CancellationToken)
                .ConfigureAwait(false);
            await localFileMoveCoordinator.CoalesceAsync(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    context.LocalFilesByPath,
                    context.RemoteFilesByPath,
                    context.FileStateByPath,
                    context.CancellationToken)
                .ConfigureAwait(false);
            // An explicitly removed source is already covered by the guarded subtree plan.
            if (context.ScopedDirectoryRename is { } rename
                && !context.Options.Scope.LocalDeletedPaths.Contains(rename.SourceRootPath, StringComparer.OrdinalIgnoreCase))
            {
                await scopedDirectoryDeleteExecutor.DeleteConfirmedScopedVirtualFilesDirectoryRenameSourceAsync(
                        context.SyncPair,
                        context.Options,
                        context.Result,
                        rename,
                        context.RemoteDirectoriesByPath,
                        context.RemoteFilesByPath,
                        context.DirectoryStateByPath,
                        context.FileStateByPath,
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }

            bool hasLocalDirectoryDeleteCandidates = HasLocalDirectoryDeleteCandidates(
                context.LocalDirectoriesByPath,
                context.RemoteDirectoriesByPath,
                context.DirectoryStateByPath);
            bool hasRemoteDirectoryDeleteCandidates = HasRemoteDirectoryDeleteCandidates(
                context.LocalDirectoriesByPath,
                context.RemoteDirectoriesByPath,
                context.DirectoryStateByPath);
            bool hasStaleDirectoryState = HasStaleDirectoryState(
                context.LocalDirectoriesByPath,
                context.RemoteDirectoriesByPath,
                context.DirectoryStateByPath);
            DirectoryContentIndex localDirectoryContentIndex = hasLocalDirectoryDeleteCandidates
                ? DirectoryContentIndex.Create(context.LocalDirectoriesByPath.Keys, context.LocalFilesByPath.Keys)
                : DirectoryContentIndex.Empty;
            DirectoryContentIndex remoteDirectoryContentIndex = hasRemoteDirectoryDeleteCandidates
                ? DirectoryContentIndex.Create(context.RemoteDirectoriesByPath.Keys, context.RemoteFilesByPath.Keys)
                : DirectoryContentIndex.Empty;
            ScopedVirtualFilesDirectoryDeletePlan? scopedDirectoryDelete =
                ScopedVirtualFilesDirectoryDeletePlanner.Build(
                    context.SyncPair,
                    context.Result,
                    context.Options,
                    new ScopedVirtualFilesDirectoryDeleteContext(
                        context.LocalDirectoriesByPath,
                        context.RemoteDirectoriesByPath,
                        context.LocalFilesByPath,
                        context.RemoteFilesByPath,
                        context.DirectoryStateByPath,
                        context.FileStateByPath));
            IReadOnlySet<string>? scopedFileDeleteKeys = context.Options.Scope.IsFull
                ? null
                : BuildExactScopedPathKeys(context.Options.Scope.LocalChangedPaths);
            IReadOnlySet<string>? scopedDirectoryDeleteKeys = context.Options.Scope.IsFull
                ? null
                : BuildExactScopedPathKeys(context.Options.Scope.LocalChangedPaths);
            IReadOnlySet<string> scopedLocalDeletedFileKeys =
                BuildExactScopedPathKeys(context.Options.Scope.LocalDeletedPaths);
            SyncDeleteGuard deleteGuard = BuildDeleteGuard(
                context.Options,
                context.LocalFilesByPath,
                context.RemoteFilesByPath,
                context.FileStateByPath,
                context.LocalDirectoriesByPath,
                context.RemoteDirectoriesByPath,
                context.DirectoryStateByPath,
                localDirectoryContentIndex,
                remoteDirectoryContentIndex,
                scopedFileDeleteKeys,
                scopedDirectoryDeleteKeys,
                scopedLocalDeletedFileKeys,
                scopedDirectoryDelete);
            IReadOnlySet<string> missingPlaceholderHashes = GetMissingPlaceholderHashes(
                context.SyncPair,
                context.LocalFilesByPath,
                context.RemoteFilesByPath,
                context.FileStateByPath);
            return new SyncDeletePlan(
                deleteGuard,
                localDirectoryContentIndex,
                remoteDirectoryContentIndex,
                scopedFileDeleteKeys,
                scopedDirectoryDeleteKeys,
                scopedLocalDeletedFileKeys,
                scopedDirectoryDelete,
                hasLocalDirectoryDeleteCandidates,
                hasLocalDirectoryDeleteCandidates || hasRemoteDirectoryDeleteCandidates || hasStaleDirectoryState,
                missingPlaceholderHashes);
        }

        public async Task ReconcilePlannedDirectoryDeletesAsync(
            SyncRunContext context,
            SyncDeletePlan deletePlan,
            IReadOnlyList<string> directoryPathKeys)
        {
            if (deletePlan.ScopedDirectoryDelete is { RootPaths.Count: > 0 })
            {
                await scopedDirectoryDeleteExecutor.DeleteConfirmedScopedVirtualFilesDirectorySubtreesAsync(
                        context.SyncPair,
                        context.Options,
                        context.Result,
                        deletePlan.DeleteGuard,
                        deletePlan.ScopedDirectoryDelete,
                        context.RemoteDirectoriesByPath,
                        context.DirectoryStateByPath,
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }

            if (!deletePlan.RequiresDirectoryReconciliation)
            {
                return;
            }

            DirectoryDeleteContext directoryDeletes = new(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    deletePlan.DeleteGuard,
                    directoryPathKeys,
                    context.LocalDirectoriesByPath,
                    context.RemoteDirectoriesByPath,
                    context.DirectoryStateByPath,
                    context.LocalFilesByPath,
                    context.RemoteFilesByPath,
                    context.FileStateByPath,
                    deletePlan.LocalDirectoryContentIndex,
                    deletePlan.RemoteDirectoryContentIndex,
                    deletePlan.ScopedDirectoryDeleteKeys,
                    deletePlan.ScopedLocalDeletedFileKeys,
                    deletePlan.ScopedDirectoryDelete,
                    context.CancellationToken);
            await directoryDeleteReconciler.ReconcileAsync(directoryDeletes).ConfigureAwait(false);
        }

        public async Task CompleteAsync(
            SyncRunContext context,
            SyncDeletePlan deletePlan,
            IReadOnlyList<string> directoryPathKeys,
            SyncFilePhaseResult filePhase)
        {
            if (deletePlan.HasLocalDirectoryDeleteCandidates)
            {
                await directoryDeleteReconciler.ReconcileEmptyLocalDirectoriesAsync(
                        context.SyncPair,
                        context.Options,
                        context.Result,
                        deletePlan.DeleteGuard,
                        directoryPathKeys,
                        context.LocalDirectoriesByPath,
                        context.RemoteDirectoriesByPath,
                        context.DirectoryStateByPath,
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }

            SyncRunProgressReporter.ReportRunProgress(
                context.Options,
                SyncRunProgressStage.Completed,
                filePhase.FilesCompleted,
                filePhase.PathKeys.Count,
                null,
                context.StartedAtUtc,
                isCompleted: true,
                bytesCompleted: filePhase.PlannedTransferBytesTotal,
                bytesTotal: filePhase.PlannedTransferBytesTotal);
            logger.LogInformation(
                "Completed sync pass for pair {SyncPairId} with {ActivityCount} activities.",
                context.SyncPair.SyncPairId,
                context.Result.TotalActivityCount);
        }
    }
}
