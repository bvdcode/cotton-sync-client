// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsVirtualFilesUploadFinalizationPairWork
    {
        private static Exception? IncludeBusyPaths(Exception? syncFailure, List<string> busyPaths)
        {
            return syncFailure is LocalFilesPendingException pending && busyPaths.Count > 0
                ? new LocalFilesPendingException(
                    pending.RelativePath,
                    pending.RetryRequest.Merge(SyncRunRequest.ForLocalChangedPaths(busyPaths)),
                    pending.Message)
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
