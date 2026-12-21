// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using static Cotton.Sync.SyncFileStateEvaluator;

namespace Cotton.Sync
{
    internal static class SyncTransferPlanner
    {
        public static void EnsureEnoughLocalFreeSpace(string localRootPath, string relativePath, long requiredBytes)
        {
            if (requiredBytes <= 0)
            {
                return;
            }

            long? availableFreeBytes = TryGetAvailableFreeBytes(localRootPath);
            if (!availableFreeBytes.HasValue || availableFreeBytes.Value >= requiredBytes)
            {
                return;
            }

            string displayPath = string.IsNullOrWhiteSpace(relativePath) ? "remote file" : relativePath;
            throw new LocalInsufficientDiskSpaceException(displayPath, requiredBytes, availableFreeBytes.Value);
        }

        private static long? TryGetAvailableFreeBytes(string localRootPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(localRootPath);
            try
            {
                string fullRoot = Path.GetFullPath(localRootPath);
                Directory.CreateDirectory(fullRoot);
                string? driveRoot = Path.GetPathRoot(fullRoot);
                if (string.IsNullOrWhiteSpace(driveRoot))
                {
                    return null;
                }

                DriveInfo drive = new DriveInfo(driveRoot);
                return drive.IsReady ? drive.AvailableFreeSpace : null;
            }
            catch (Exception exception) when (exception is ArgumentException
                or IOException
                or NotSupportedException
                or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public static long Preflight(SyncRunContext context, IReadOnlyList<string> pathKeys)
        {
            long? freeBytes = TryGetAvailableFreeBytes(context.SyncPair.LocalRootPath);
            long totalTransferBytes = 0;
            foreach (string key in pathKeys)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                context.LocalFilesByPath.TryGetValue(key, out LocalFileSnapshot? local);
                context.RemoteFilesByPath.TryGetValue(key, out RemoteFileSnapshot? remote);
                context.FileStateByPath.TryGetValue(key, out SyncStateEntry? state);
                (long transferBytes, long downloadBytes, long replacedLocalBytes) =
                    Estimate(context.SyncPair, local, remote, state);

                if (freeBytes is long available && downloadBytes > 0)
                {
                    if (available < downloadBytes)
                    {
                        string relativePath = local?.RelativePath ?? remote?.RelativePath ?? state?.RelativePath ?? key;
                        throw new LocalInsufficientDiskSpaceException(relativePath, downloadBytes, available);
                    }

                    freeBytes = available + (replacedLocalBytes - downloadBytes);
                }

                totalTransferBytes += Math.Max(0, transferBytes);
            }

            return totalTransferBytes;
        }

        public static (long TransferBytes, long DownloadBytes, long ReplacedLocalBytes) Estimate(
            SyncPair syncPair,
            LocalFileSnapshot? local,
            RemoteFileSnapshot? remote,
            SyncStateEntry? state)
        {
            if (state is null)
            {
                return EstimateWithoutBaseline(syncPair, local, remote);
            }

            if (local is not null && IsLocalOnlineOnlyPlaceholderBaseline(syncPair, local, state))
            {
                return remote is not null && remote.File.SizeBytes > 0 && !RemoteMatchesBaseline(remote.File, state)
                    ? (remote.File.SizeBytes, remote.File.SizeBytes, 0)
                    : default;
            }

            if (LocalAndRemoteContentMatches(local, remote))
            {
                return default;
            }

            SyncFileChangeKind change = ResolveTrackedFileChange(CreateFileChangeState(state, local, remote));
            return change switch
            {
                SyncFileChangeKind.Upload => (local!.SizeBytes, 0, 0),
                SyncFileChangeKind.Download => (remote!.File.SizeBytes, remote.File.SizeBytes, local?.SizeBytes ?? 0),
                SyncFileChangeKind.Conflict when remote is not null => (remote.File.SizeBytes, remote.File.SizeBytes, 0),
                SyncFileChangeKind.Conflict => (local?.SizeBytes ?? 0, 0, 0),
                SyncFileChangeKind.None or SyncFileChangeKind.DeleteState
                    or SyncFileChangeKind.DeleteLocal or SyncFileChangeKind.DeleteRemote => default,
                _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
            };
        }

        private static (long TransferBytes, long DownloadBytes, long ReplacedLocalBytes) EstimateWithoutBaseline(
            SyncPair syncPair,
            LocalFileSnapshot? local,
            RemoteFileSnapshot? remote)
        {
            if (remote is null)
            {
                return (local?.SizeBytes ?? 0, 0, 0);
            }

            if (local is null)
            {
                return syncPair.MaterializationMode switch
                {
                    SyncPairMaterializationMode.WindowsVirtualFiles => default,
                    SyncPairMaterializationMode.FullMirror => (remote.File.SizeBytes, remote.File.SizeBytes, 0),
                    _ => throw new ArgumentOutOfRangeException(nameof(syncPair), syncPair.MaterializationMode, null),
                };
            }

            // The conflict resolver checks disk space at the point where it writes the untracked copy.
            return !string.IsNullOrWhiteSpace(local.ContentHash)
                && !ContentMatches(local.ContentHash, remote.File.ContentHash)
                ? (remote.File.SizeBytes, 0, 0)
                : default;
        }
    }
}
