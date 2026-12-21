// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync
{
    internal class MissingOnlineOnlyFileVerifier(
        ISyncStateStore stateStore,
        ILocalFileMetadataPathLookupScanner? scanner,
        ILocalPlaceholderFileIdReader? reader)
    {
        public async Task<SyncRunResult> VerifyAsync(
            SyncPair pair, SyncRunOptions options, CancellationToken cancellationToken)
        {
            if (pair.MaterializationMode != SyncPairMaterializationMode.WindowsVirtualFiles || scanner is null)
            {
                throw new InvalidOperationException("Checking missing online-only files requires Windows virtual file metadata.");
            }

            IReadOnlyList<string> paths = options.Scope.MissingOnlineOnlyPaths;
            LocalTreeLookupSnapshot local = await scanner.ScanPathMetadataLookupsAsync(
                    pair.LocalRootPath, paths, progress: null, includeDirectoryDescendants: false, cancellationToken)
                .ConfigureAwait(false);
            SyncRunResult result = new();
            // A completed delete or move has already removed the old path from sync state.
            await foreach (SyncStateEntry entry in stateStore.LoadEntriesByPathKeysAsync(
                    pair.SyncPairId, paths.Select(SyncPath.ToKey), cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesTrackedFile(pair, entry, local))
                {
                    SyncActivityReporter.ReportMissingOnlineOnlyFile(result, options, entry.RelativePath);
                }
            }

            return result;
        }

        private bool MatchesTrackedFile(SyncPair pair, SyncStateEntry entry, LocalTreeLookupSnapshot local)
        {
            return entry.Kind == SyncEntryKind.File
                && entry.RemoteFileId is Guid id && id != Guid.Empty
                && local.FilesByPath.TryGetValue(SyncPath.ToKey(entry.RelativePath), out LocalFileSnapshot? file)
                && file.IsCloudFilesPlaceholder
                && entry.RemoteSizeBytes == file.SizeBytes
                && reader?.ReadFileId(pair, entry.RelativePath) == id;
        }
    }
}
