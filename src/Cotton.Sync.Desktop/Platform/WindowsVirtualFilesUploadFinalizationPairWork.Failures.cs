// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsVirtualFilesUploadFinalizationPairWork
    {
        // The contents of a marked folder are not scanned again, so an interrupted pass leaves its new folders unmarked.
        private async Task<(IReadOnlyList<string> Files, Exception? Failure)> PostponeFoldersAsync(
            SyncPairSettings syncPair,
            IReadOnlyList<string> paths,
            LocalFilesPendingException interrupted,
            CancellationToken cancellationToken)
        {
            List<string> files = [];
            List<string> folders = [];
            foreach (string path in paths)
            {
                SyncStateEntry? state = await _stateStore
                    .GetAsync(syncPair.Id.ToString("D"), path, cancellationToken)
                    .ConfigureAwait(false);
                (state is { Kind: SyncEntryKind.Directory } ? folders : files).Add(path);
            }

            return (files, IncludeBusyPaths(interrupted, folders));
        }

        private static Exception? IncludeBusyPaths(Exception? syncFailure, List<string> busyPaths)
        {
            return syncFailure is LocalFilesPendingException pending && busyPaths.Count > 0
                ? new LocalFilesPendingException(
                    pending.RelativePath,
                    pending.RetryRequest.Merge(SyncRunRequest.ForLocalChangedPaths(busyPaths)),
                    pending.Message,
                    pending.InnerException)
                : syncFailure;
        }

        private static LocalFilesPendingException CreatePendingFailure(List<string> busyPaths)
        {
            return new LocalFilesPendingException(
                busyPaths[0],
                SyncRunRequest.ForLocalChangedPaths(busyPaths),
                "Files changed or were in use before Cloud Files finalization: " + string.Join("; ", busyPaths.Take(8)));
        }

        private static void ThrowIfFinalizationFailed(
            List<string> failures, bool canResumeFromState, Exception? syncFailure)
        {
            if (failures.Count > 0)
            {
                string message = VirtualFileUserFacingCopy.CreateMetadataIncompleteMessage(failures);
                if (syncFailure is not null)
                {
                    message = syncFailure.Message + Environment.NewLine + Environment.NewLine + message;
                }

                if (syncFailure is null && canResumeFromState)
                {
                    throw new SyncFileMetadataPendingException(message);
                }

                throw new SyncActionRequiredException(message);
            }

            if (syncFailure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(syncFailure).Throw();
            }
        }
    }
}
