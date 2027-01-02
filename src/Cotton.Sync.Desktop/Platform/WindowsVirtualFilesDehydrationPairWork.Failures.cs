// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.SyncPairs;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsVirtualFilesDehydrationPairWork
    {
        private async Task<bool> TryHandleDehydrationWithFailureIsolationAsync(
            SyncPairSettings syncPair,
            WindowsVirtualFilesAvailabilityRun run,
            string relativePath,
            Action<string>? dehydrationStarting,
            CancellationToken cancellationToken)
        {
            try
            {
                return await TryHandleManualDehydrationAsync(
                        syncPair, relativePath, dehydrationStarting, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (IsLocalFileBusy(exception))
            {
                RecordDehydrationPostponed(
                    syncPair, relativePath, "The file is in use and stays available on this device. ", exception);
                return false;
            }
            catch (WindowsCloudFilesNativeException exception)
                when (exception.Operation == "CfDehydratePlaceholder" && !exception.IsMissingPath)
            {
                RecordDehydrationPostponed(
                    syncPair,
                    relativePath,
                    "Windows could not free up local space. Tracked file state was preserved; continuing synchronization. ",
                    exception);
                run.DeferredDehydrationPaths.Add(relativePath);
                return false;
            }
        }

        private static bool IsLocalFileBusy(Exception exception)
        {
            return exception switch
            {
                WindowsCloudFilesNativeException { Operation: "CfDehydratePlaceholder" } native =>
                    WindowsCloudFilesNativeOperationExecutor.IsPlaceholderBusy(native)
                    || WindowsCloudFilesNativeOperationExecutor.IsSharingViolation(native),
                IOException => WindowsCloudFilesNativeOperationExecutor.IsSharingViolation(exception),
                _ => false,
            };
        }

        private void RecordDehydrationPostponed(
            SyncPairSettings syncPair,
            string relativePath,
            string details,
            Exception exception)
        {
            _diagnostics.Record(
                "manual-free-up-space",
                "deferred",
                syncPair.Id.ToString("D"),
                syncPair.LocalRootPath,
                relativePath,
                details + exception.Message,
                exception.HResult);
        }
    }
}
