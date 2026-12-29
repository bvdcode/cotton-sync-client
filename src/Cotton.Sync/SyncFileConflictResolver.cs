// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using static Cotton.Sync.LocalUploadPolicy;
using static Cotton.Sync.SyncBaselineFactory;
using static Cotton.Sync.SyncTransferPlanner;

namespace Cotton.Sync
{
    internal class SyncFileConflictResolver(
        SyncFileMaterializer fileMaterializer,
        SyncRemoteFileTransfer fileTransfer,
        ISyncStateStore stateStore)
    {
        public async Task PreserveAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            string relativePath,
            LocalFileSnapshot? local,
            NodeFileManifestDto? remoteFile,
            CancellationToken cancellationToken)
        {
            if (local is not null && remoteFile is not null)
            {
                await PreserveDivergedConflictAsync(
                        syncPair,
                        options,
                        result,
                        relativePath,
                        local,
                        remoteFile,
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            string? details = null;
            if (local is not null)
            {
                details = await PreserveRemoteDeletionConflictAsync(
                        syncPair,
                        options,
                        relativePath,
                        local,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (remoteFile is not null)
            {
                details = await PreserveLocalDeletionConflictAsync(
                        syncPair,
                        options,
                        relativePath,
                        remoteFile,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            SyncActivityReporter.ReportActivity(result, options, SyncActivityKind.Conflict, relativePath, details);
        }

        private async Task PreserveDivergedConflictAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            string relativePath,
            LocalFileSnapshot local,
            NodeFileManifestDto remoteFile,
            CancellationToken cancellationToken)
        {
            if (ShouldDefer(local, options, out TimeSpan remainingQuietTime))
            {
                ReportDeferred(result, options, relativePath, remainingQuietTime);
                return;
            }

            await fileMaterializer.DownloadAsync(
                    syncPair,
                    options,
                    result,
                    relativePath,
                    remoteFile,
                    cancellationToken,
                    expectedLocalContentHash: remoteFile.ContentHash)
                .ConfigureAwait(false);
        }

        private async Task<string> PreserveRemoteDeletionConflictAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            string relativePath,
            LocalFileSnapshot local,
            CancellationToken cancellationToken)
        {
            NodeFileManifestDto uploaded = await fileTransfer.UploadFileWithProgressAsync(
                    syncPair.RemoteRootNodeId,
                    relativePath,
                    local,
                    null,
                    options,
                    cancellationToken)
                .ConfigureAwait(false);
            string localContentHash = ResolveUploadedLocalContentHash(local, uploaded);
            local.ContentHash = localContentHash;
            await stateStore.UpsertAsync(
                    BuildBaseline(syncPair, relativePath, localContentHash, local.LastWriteUtc, local.SizeBytes, uploaded),
                    cancellationToken)
                .ConfigureAwait(false);
            return "Remote deletion conflicted with local change; local version was uploaded again.";
        }

        private async Task<string> PreserveLocalDeletionConflictAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            string relativePath,
            NodeFileManifestDto remoteFile,
            CancellationToken cancellationToken)
        {
            EnsureEnoughLocalFreeSpace(syncPair.LocalRootPath, relativePath, remoteFile.SizeBytes);
            await fileTransfer.WriteRemoteFileAfterLocalDeletionAsync(
                    syncPair,
                    options,
                    relativePath,
                    relativePath,
                    remoteFile,
                    cancellationToken)
                .ConfigureAwait(false);
            await stateStore.UpsertAsync(
                    BuildBaseline(
                        syncPair,
                        relativePath,
                        remoteFile.ContentHash,
                        remoteFile.UpdatedAt,
                        remoteFile.SizeBytes,
                        remoteFile),
                    cancellationToken)
                .ConfigureAwait(false);
            return "Local deletion conflicted with remote change; remote version was restored locally.";
        }
    }
}
