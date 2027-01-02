// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync
{
    internal class MovedItemDetector(
        SyncTreeScanner treeScanner,
        ILocalPlaceholderDirectoryIdReader? directoryIdReader,
        ILocalPlaceholderFileIdReader? fileIdReader)
    {
        // An item that moves during the scan looks deleted, so the disk is searched for it before a cloud deletion.
        public async Task ThrowIfMissingItemMovedAsync(SyncRunContext context)
        {
            if (context.SyncPair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles
                || (!context.Options.Scope.IsFull && !HasUnexplainedAbsence(context)))
            {
                return;
            }

            HashSet<Guid> missingDirectories = context.DirectoryStateByPath
                .Where(item => !context.LocalDirectoriesByPath.ContainsKey(item.Key)
                    && context.RemoteDirectoriesByPath.ContainsKey(item.Key))
                .Select(static item => item.Value.RemoteNodeId).OfType<Guid>().ToHashSet();
            ILookup<long?, Guid?> missingFiles = context.FileStateByPath
                .Where(item => !context.LocalFilesByPath.ContainsKey(item.Key)
                    && context.RemoteFilesByPath.ContainsKey(item.Key))
                .ToLookup(static item => item.Value.RemoteSizeBytes, static item => item.Value.RemoteFileId);
            if (missingDirectories.Count == 0 && missingFiles.Count == 0)
            {
                return;
            }

            LocalTreeLookupSnapshot? local = await treeScanner.ScanLocalTreeLookupsAsync(
                context.SyncPair.LocalRootPath, progress: null, context.CancellationToken).ConfigureAwait(false);
            if (local is null)
            {
                return;
            }

            foreach ((string key, LocalDirectorySnapshot directory) in local.DirectoriesByPath)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (missingDirectories.Count > 0
                    && !context.LocalDirectoriesByPath.ContainsKey(key)
                    && directoryIdReader?.ReadDirectoryId(context.SyncPair, directory.RelativePath) is Guid id
                    && missingDirectories.Contains(id))
                {
                    throw new LocalFolderMovedException(directory.RelativePath);
                }
            }

            foreach ((string key, LocalFileSnapshot file) in local.FilesByPath)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (missingFiles.Contains(file.SizeBytes)
                    && !context.LocalFilesByPath.ContainsKey(key)
                    && fileIdReader?.ReadFileId(context.SyncPair, file.RelativePath) is Guid id
                    && missingFiles[file.SizeBytes].Contains(id))
                {
                    throw new LocalFolderMovedException(file.RelativePath);
                }
            }
        }

        private static bool HasUnexplainedAbsence(SyncRunContext context)
        {
            SyncRunScope scope = context.Options.Scope;
            HashSet<string> removed = LocalRemovals.Find(scope, context.LocalDirectoriesByPath);
            return scope.LocalChangedPaths.Concat(scope.LocalRenames.Select(static rename => rename.TargetPath))
                .Any(path => IsAbsent(context, SyncPath.ToKey(path)) && !HeldSyncPaths.IsHeld(SyncPath.ToKey(path), removed)
                    && !SyncPathIgnoreRules.ShouldIgnore(path));
        }

        private static bool IsAbsent(SyncRunContext context, string key)
        {
            return !context.LocalDirectoriesByPath.ContainsKey(key)
                && !context.LocalFilesByPath.ContainsKey(key)
                && !context.DirectoryStateByPath.ContainsKey(key)
                && !context.FileStateByPath.ContainsKey(key)
                && !context.RemoteDirectoriesByPath.ContainsKey(key)
                && !context.RemoteFilesByPath.ContainsKey(key);
        }
    }
}
