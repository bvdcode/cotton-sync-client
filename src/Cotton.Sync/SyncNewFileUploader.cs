// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;

namespace Cotton.Sync
{
    internal class SyncNewFileUploader(SyncFileUploadExecutor uploadExecutor, ISyncStateStore stateStore)
    {
        private const long MaximumFileSizeBytes = 8 * 1024 * 1024;
        private const int ConcurrentUploads = 4;

        public static bool CanUpload(SyncRunContext context, string pathKey)
        {
            return !context.RemoteFilesByPath.ContainsKey(pathKey)
                && !context.FileStateByPath.ContainsKey(pathKey)
                && context.LocalFilesByPath.TryGetValue(pathKey, out LocalFileSnapshot? local)
                && !local.IsCloudFilesOnlineOnlyPlaceholder
                && local.SizeBytes <= MaximumFileSizeBytes
                && !context.Result.IsLocalPathDeferred(local.RelativePath);
        }

        public async Task UploadAsync(
            SyncRunContext context,
            IReadOnlyCollection<string> pathKeys,
            IReadOnlySet<string> missingPlaceholderHashes,
            Func<string, Func<Task>, Task> reconcileAsync,
            Func<string, Task> reconcileSeparatelyAsync)
        {
            Queue<string> waitingKeys = new(pathKeys);
            Queue<(string PathKey, SyncFileUpload? Upload)> uploads = [];
            List<SyncStateEntry> pendingStates = [];
            Task savingStates = Task.CompletedTask;
            using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                context.CancellationToken);
            try
            {
                while (waitingKeys.Count > 0 || uploads.Count > 0)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    while (uploads.Count < ConcurrentUploads && waitingKeys.TryDequeue(out string? waitingKey))
                    {
                        uploads.Enqueue((
                            waitingKey,
                            uploadExecutor.Start(
                                context, context.LocalFilesByPath[waitingKey], missingPlaceholderHashes, cancellation.Token)));
                    }

                    (string pathKey, SyncFileUpload? upload) = uploads.Dequeue();
                    await reconcileAsync(
                            pathKey,
                            () => CompleteAsync(context, pathKey, upload, pendingStates, reconcileSeparatelyAsync))
                        .ConfigureAwait(false);
                    if (savingStates.IsCompleted)
                    {
                        await savingStates.ConfigureAwait(false);
                        savingStates = StartSaving(pendingStates);
                    }
                }
            }
            finally
            {
                await cancellation.CancelAsync().ConfigureAwait(false);
                await CollectUnprocessedAsync(context.SyncPair, uploads, pendingStates).ConfigureAwait(false);
                await savingStates.ConfigureAwait(false);
                await StartSaving(pendingStates).ConfigureAwait(false);
            }
        }

        private async Task CompleteAsync(
            SyncRunContext context,
            string pathKey,
            SyncFileUpload? upload,
            List<SyncStateEntry> pendingStates,
            Func<string, Task> reconcileSeparatelyAsync)
        {
            if (upload is null || !await upload.IsNewContent.ConfigureAwait(false))
            {
                await reconcileSeparatelyAsync(pathKey).ConfigureAwait(false);
                return;
            }

            SyncStateEntry? state = await uploadExecutor.CompleteAsync(context, upload).ConfigureAwait(false);
            if (state is not null)
            {
                pendingStates.Add(state);
            }
        }

        private static async Task CollectUnprocessedAsync(
            SyncPair syncPair,
            IEnumerable<(string PathKey, SyncFileUpload? Upload)> uploads,
            List<SyncStateEntry> pendingStates)
        {
            foreach (SyncFileUpload upload in uploads.Select(static item => item.Upload).OfType<SyncFileUpload>())
            {
                await ((Task)upload.Uploading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (upload.Uploading.IsCompletedSuccessfully
                    && await upload.Uploading.ConfigureAwait(false) is { } uploaded)
                {
                    pendingStates.Add(SyncFileUploadExecutor.CreateUploadedState(
                        syncPair,
                        upload.Local.RelativePath,
                        upload.Local,
                        uploaded));
                }
            }
        }

        private Task StartSaving(List<SyncStateEntry> pendingStates)
        {
            if (pendingStates.Count == 0)
            {
                return Task.CompletedTask;
            }

            SyncStateEntry[] states = [.. pendingStates];
            pendingStates.Clear();
            return Task.Run(() => stateStore.UpsertManyAsync(states, CancellationToken.None));
        }
    }
}
