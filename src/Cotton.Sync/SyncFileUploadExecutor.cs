// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.LocalUploadPolicy;
using static Cotton.Sync.RemoteSyncErrorClassifier;
using static Cotton.Sync.SyncBaselineFactory;
using static Cotton.Sync.SyncFileStateEvaluator;

namespace Cotton.Sync
{
    internal class SyncFileUploadExecutor(
        SyncLocalContentHashResolver contentHashResolver,
        SyncRemoteFileTransfer fileTransfer,
        SyncFileConflictResolver conflictResolver,
        ISyncStateStore stateStore,
        ILogger logger)
    {
        public SyncFileUpload? Start(
            SyncRunContext context,
            LocalFileSnapshot local,
            IReadOnlySet<string> missingPlaceholderHashes,
            CancellationToken cancellationToken)
        {
            if (ShouldDefer(local, context.Options, out _))
            {
                return null;
            }

            SyncFileUploadProgress progress = new();
            SyncRunOptions options = new() { TransferProgress = progress };
            Task<bool> isNewContent = IsNewContentAsync(local, options, missingPlaceholderHashes, cancellationToken);
            return new SyncFileUpload(
                local,
                progress,
                isNewContent,
                UploadNewContentAsync(context.SyncPair, local, options, isNewContent, cancellationToken));
        }

        public async Task<SyncStateEntry?> CompleteAsync(SyncRunContext context, SyncFileUpload upload)
        {
            upload.Progress.ForwardTo(context.Options.TransferProgress);
            LocalFileSnapshot local = upload.Local;
            NodeFileManifestDto? uploaded = await TryUploadWithConflictHandlingAsync(
                    context.SyncPair,
                    context.Options,
                    context.Result,
                    local.RelativePath,
                    local,
                    existingRemoteFile: null,
                    async () => (await upload.Uploading.ConfigureAwait(false))!,
                    context.CancellationToken)
                .ConfigureAwait(false);
            if (uploaded is null)
            {
                return null;
            }

            SyncActivityReporter.ReportActivity(
                context.Result,
                context.Options,
                SyncActivityKind.Uploaded,
                local.RelativePath,
                null);
            return CreateUploadedState(context.SyncPair, local.RelativePath, local, uploaded);
        }

        public static SyncStateEntry CreateUploadedState(
            SyncPair syncPair,
            string relativePath,
            LocalFileSnapshot local,
            NodeFileManifestDto uploaded)
        {
            string localContentHash = ResolveUploadedLocalContentHash(local, uploaded);
            local.ContentHash = localContentHash;
            return BuildBaseline(syncPair, relativePath, localContentHash, local.LastWriteUtc, local.SizeBytes, uploaded);
        }

        private async Task<bool> IsNewContentAsync(
            LocalFileSnapshot local,
            SyncRunOptions options,
            IReadOnlySet<string> missingPlaceholderHashes,
            CancellationToken cancellationToken)
        {
            await contentHashResolver.EnsureAsync(local, options, cancellationToken).ConfigureAwait(false);
            return !missingPlaceholderHashes.Contains(local.ContentHash);
        }

        private async Task<NodeFileManifestDto?> UploadNewContentAsync(
            SyncPair syncPair,
            LocalFileSnapshot local,
            SyncRunOptions options,
            Task<bool> isNewContent,
            CancellationToken cancellationToken)
        {
            if (!await isNewContent.ConfigureAwait(false))
            {
                return null;
            }

            return await fileTransfer.UploadFileWithProgressAsync(
                    syncPair.RemoteRootNodeId,
                    local.RelativePath,
                    local,
                    existingRemoteFile: null,
                    options,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        public async Task UploadAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            string relativePath,
            LocalFileSnapshot local,
            NodeFileManifestDto? existingRemoteFile,
            CancellationToken cancellationToken)
        {
            if (ShouldDefer(local, options, out TimeSpan remainingQuietTime))
            {
                ReportDeferred(result, options, relativePath, remainingQuietTime);
                return;
            }

            await contentHashResolver.EnsureAsync(local, options, cancellationToken).ConfigureAwait(false);
            NodeFileManifestDto? uploaded = await TryUploadWithConflictHandlingAsync(
                    syncPair,
                    options,
                    result,
                    relativePath,
                    local,
                    existingRemoteFile,
                    () => fileTransfer.UploadFileWithProgressAsync(
                        syncPair.RemoteRootNodeId,
                        relativePath,
                        local,
                        existingRemoteFile,
                        options,
                        cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
            if (uploaded is null)
            {
                return;
            }

            await stateStore.UpsertAsync(CreateUploadedState(syncPair, relativePath, local, uploaded), cancellationToken)
                .ConfigureAwait(false);
            SyncActivityReporter.ReportActivity(result, options, SyncActivityKind.Uploaded, relativePath, null);
        }

        private async Task<NodeFileManifestDto?> TryUploadWithConflictHandlingAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            string relativePath,
            LocalFileSnapshot local,
            NodeFileManifestDto? existingRemoteFile,
            Func<Task<NodeFileManifestDto>> upload,
            CancellationToken cancellationToken)
        {
            try
            {
                return await upload().ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (existingRemoteFile is not null && IsPreconditionFailed(exception))
            {
                NodeFileManifestDto? latestRemoteFile = await fileTransfer.FindLatestRemoteFileAsync(syncPair, relativePath, cancellationToken).ConfigureAwait(false);
                if (latestRemoteFile is null)
                {
                    await conflictResolver.PreserveAsync(
                        syncPair,
                        options,
                        result,
                        relativePath,
                        local,
                        remoteFile: null,
                        cancellationToken)
                        .ConfigureAwait(false);
                    return null;
                }

                await conflictResolver.PreserveAsync(
                    syncPair,
                    options,
                    result,
                    relativePath,
                    local,
                    latestRemoteFile,
                    cancellationToken).ConfigureAwait(false);
                return null;
            }
            catch (HttpRequestException exception) when (existingRemoteFile is null && IsConflict(exception))
            {
                NodeFileManifestDto? latestRemoteFile = await fileTransfer.FindLatestRemoteFileAsync(
                        syncPair,
                        relativePath,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (latestRemoteFile is null)
                {
                    throw;
                }

                return await ResolveRemoteCreateConflictAsync(
                        syncPair,
                        options,
                        result,
                        relativePath,
                        local,
                        latestRemoteFile,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (LocalFileUnavailableException exception)
            {
                ReportUnavailable(result, options, relativePath, exception);
                return null;
            }
        }

        private async Task<NodeFileManifestDto?> ResolveRemoteCreateConflictAsync(
            SyncPair syncPair,
            SyncRunOptions options,
            SyncRunResult result,
            string relativePath,
            LocalFileSnapshot local,
            NodeFileManifestDto latestRemoteFile,
            CancellationToken cancellationToken)
        {
            bool contentMatches = ContentMatches(local.ContentHash, latestRemoteFile.ContentHash)
                && local.SizeBytes == latestRemoteFile.SizeBytes;
            if (!contentMatches)
            {
                await conflictResolver.PreserveAsync(
                        syncPair,
                        options,
                        result,
                        relativePath,
                        local,
                        latestRemoteFile,
                        cancellationToken)
                    .ConfigureAwait(false);
                return null;
            }

            logger.LogInformation(
                "Remote file create for {RelativePath} hit conflict after matching content was committed; reusing file {RemoteFileId}.",
                relativePath,
                latestRemoteFile.Id);
            return latestRemoteFile;
        }
    }
}
