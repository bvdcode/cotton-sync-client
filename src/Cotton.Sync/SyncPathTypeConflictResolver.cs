// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class SyncPathTypeConflictResolver(
        ILocalFileSyncWriter localWriter,
        ISyncStateStore stateStore,
        ILogger logger)
    {
        public async Task ResolveAsync(SyncRunContext context)
        {
            await ResolveLocalDirectoryRemoteFileConflictsAsync(context).ConfigureAwait(false);
            await ResolveLocalFileRemoteDirectoryConflictsAsync(context).ConfigureAwait(false);
        }

        private async Task ResolveLocalDirectoryRemoteFileConflictsAsync(SyncRunContext context)
        {
            foreach ((string key, LocalDirectorySnapshot localDirectory) in context.LocalDirectoriesByPath.ToArray())
            {
                if (!context.RemoteFilesByPath.ContainsKey(key))
                {
                    continue;
                }

                await ResolveAsync(
                        context,
                        key,
                        localDirectory.RelativePath,
                        () => ReleaseDirectoryPathAsync(context, localDirectory))
                    .ConfigureAwait(false);
            }
        }

        private async Task ResolveLocalFileRemoteDirectoryConflictsAsync(SyncRunContext context)
        {
            foreach ((string key, LocalFileSnapshot localFile) in context.LocalFilesByPath.ToArray())
            {
                if (!context.RemoteDirectoriesByPath.ContainsKey(key))
                {
                    continue;
                }

                await ResolveAsync(
                        context,
                        key,
                        localFile.RelativePath,
                        () => ReleaseFilePathAsync(context, localFile))
                    .ConfigureAwait(false);
            }
        }

        private async Task ResolveAsync(
            SyncRunContext context,
            string key,
            string relativePath,
            Func<Task> releasePathAsync)
        {
            try
            {
                await releasePathAsync().ConfigureAwait(false);
            }
            catch (LocalFileUnavailableException exception)
            {
                HashSet<string> held = new(StringComparer.OrdinalIgnoreCase) { key };
                BusyLocalItemDeferral.DeferSubtrees(context, logger, relativePath, held, exception);
                return;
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

        private async Task ReleaseDirectoryPathAsync(SyncRunContext context, LocalDirectorySnapshot localDirectory)
        {
            string relativePath = localDirectory.RelativePath;
            bool hasLocalEntries = Directory.Exists(localDirectory.FullPath)
                && Directory.EnumerateFileSystemEntries(localDirectory.FullPath).Any();
            if (!hasLocalEntries)
            {
                await localWriter.DeleteDirectoryAsync(
                        context.SyncPair.LocalRootPath,
                        relativePath,
                        context.CancellationToken)
                    .ConfigureAwait(false);
                return;
            }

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

        private async Task ReleaseFilePathAsync(SyncRunContext context, LocalFileSnapshot localFile)
        {
            string relativePath = localFile.RelativePath;
            string conflictPath = localWriter.CreateConflictRelativePath(
                context.SyncPair.LocalRootPath,
                relativePath,
                DateTime.UtcNow);
            await localWriter.MoveFileAsync(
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
                "Local file was preserved as " + conflictPath + " before applying the remote folder.");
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
    }
}
