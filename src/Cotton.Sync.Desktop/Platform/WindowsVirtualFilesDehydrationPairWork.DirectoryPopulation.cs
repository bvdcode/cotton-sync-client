using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsVirtualFilesDehydrationPairWork
    {
        private async Task EnsureManualRootPopulationAsync(
            SyncPairSettings syncPair,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            WindowsCloudFilesPlaceholderState placeholderState = _cloudFiles.GetPlaceholderState(syncPair);
            if (!placeholderState.HasFlag(WindowsCloudFilesPlaceholderState.Partial)
                && !placeholderState.HasFlag(WindowsCloudFilesPlaceholderState.PartiallyOnDisk))
            {
                return;
            }

            SyncRunRequest populationRequest = SyncRunRequest.ForFull(request.Causes);
            await _inner.RunOnceAsync(syncPair, populationRequest, cancellationToken).ConfigureAwait(false);
            _diagnostics.Record(
                "manual-always-keep-root",
                "populated",
                syncPair.Id.ToString("D"),
                syncPair.LocalRootPath,
                ".",
                "Refreshed the remote descendants of a partially populated sync root before hydration.");
        }

        private async Task EnsureManualDirectoryPopulationAsync(
            SyncPairSettings syncPair,
            string normalizedPath,
            SyncRunRequest request,
            CancellationToken cancellationToken)
        {
            WindowsCloudFilesPlaceholderState placeholderState = _cloudFiles.GetPlaceholderState(
                syncPair,
                normalizedPath);
            if (!placeholderState.HasFlag(WindowsCloudFilesPlaceholderState.Partial)
                && !placeholderState.HasFlag(WindowsCloudFilesPlaceholderState.PartiallyOnDisk))
            {
                return;
            }

            SyncRunRequest populationRequest = SyncRunRequest.ForLocalChangedPaths(
                [normalizedPath],
                request.Causes);
            await _inner.RunOnceAsync(syncPair, populationRequest, cancellationToken).ConfigureAwait(false);
            _diagnostics.Record(
                "manual-always-keep-directory",
                "populated",
                syncPair.Id.ToString("D"),
                syncPair.LocalRootPath,
                normalizedPath,
                "Refreshed the remote descendants of a partially populated directory before hydration.");
        }
    }
}
