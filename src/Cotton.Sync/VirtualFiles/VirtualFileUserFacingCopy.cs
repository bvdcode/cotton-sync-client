// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;

namespace Cotton.Sync.VirtualFiles
{
    /// <summary>
    /// Keeps Windows virtual-files wording consistent across GUI, CLI, and diagnostics.
    /// </summary>
    public static class VirtualFileUserFacingCopy
    {
        public const string FullMirrorModeLabel = "Full mirror";
        public const string WindowsVirtualFilesModeLabel = "Windows virtual files";
        public const string CreatingCloudFilesProgressLabel = "Making cloud files available";
        public const string PreparingCloudFilesProgressLabel = "Preparing cloud files";
        public const string CreatingCloudFilesCliStage = "making cloud files available";
        public const string CloudFileAvailableActivityVerb = "Made cloud file available";
        public const string CloudFilesProgressUnit = "cloud files";
        public const string CloudItemsProgressUnit = "cloud items";
        public const string RemoteOnlyLocalChangeRequiresActionMessage =
            "Could not confirm whether this online-only file was deleted or moved locally. Cotton kept the cloud copy. Retry to check again.";
        public const string CloudFilesPlaceholderFailedMessage =
            "Windows virtual files could not make a cloud file available in File Explorer. Check diagnostics and retry sync.";

        private const string FolderLocationUnconfirmedMessage =
            "Cotton couldn't match this folder to its cloud copy. Some changes may be missing on this device or in the cloud.";

        private const string FolderMoveConflictMessage =
            "Folder sync paused. Cotton couldn't verify that all files are in the new location.";

        public static string CreateFolderMoveConflictMessage(string source, string target)
        {
            return string.Join(Environment.NewLine, FolderMoveConflictMessage, string.Empty,
                $"From  {source}", $"To  {target}");
        }

        public static string CreateFolderLocationUnconfirmedMessage(string path)
        {
            return FolderLocationUnconfirmedMessage + Environment.NewLine + Environment.NewLine + path;
        }

        public static bool IsFolderLocationUnconfirmedMessage(string? message)
        {
            return message?.StartsWith(FolderLocationUnconfirmedMessage, StringComparison.Ordinal) == true
                || message?.StartsWith(FolderMoveConflictMessage, StringComparison.Ordinal) == true;
        }

        public const string CloudFilesMetadataIncompleteMessage =
            "Windows could not finish cloud file setup (0x80070299). "
            + "Affected files remain on this device. Other files can still sync.";

        public const string CloudFilesDehydrationIncompleteTitle = "Free up space incomplete";

        public const string CloudFilesDehydrationIncompleteMessage =
            "Windows could not free up space for the files below (0x80070299). "
            + "File synchronization can continue.";

        public static string CreateMissingOnlineOnlyMessage(IReadOnlyList<string> paths)
        {
            const int visiblePathLimit = 5;
            string message = paths.Count == 1
                ? RemoteOnlyLocalChangeRequiresActionMessage
                : $"Could not confirm whether {paths.Count} online-only files were deleted or moved locally. Cotton kept the cloud copies. Retry to check again.";
            return message + Environment.NewLine + Environment.NewLine
                + string.Join(Environment.NewLine, paths.Take(visiblePathLimit));
        }

        public static string CreateDehydrationIncompleteMessage(IReadOnlyList<string> paths)
        {
            return CloudFilesDehydrationIncompleteMessage + Environment.NewLine + Environment.NewLine
                + string.Join(Environment.NewLine, paths);
        }

        public static bool IsDehydrationIncompleteMessage(string? message)
        {
            return message?.StartsWith(CloudFilesDehydrationIncompleteMessage, StringComparison.Ordinal) == true;
        }

        public static bool IsCloudFilesIncompleteMessage(string? message)
        {
            return IsMetadataIncompleteMessage(message) || IsDehydrationIncompleteMessage(message)
                || IsFolderLocationUnconfirmedMessage(message);
        }

        public static string CreateMetadataIncompleteMessage(IReadOnlyList<string> paths)
        {
            return CloudFilesMetadataIncompleteMessage + Environment.NewLine + Environment.NewLine
                + string.Join(Environment.NewLine, paths);
        }

        public static bool IsMetadataIncompleteMessage(string? message)
        {
            return message?.StartsWith(CloudFilesMetadataIncompleteMessage, StringComparison.Ordinal) == true;
        }

        public static string GetHydrationStateLabel(SyncPlaceholderHydrationState state)
        {
            return state switch
            {
                SyncPlaceholderHydrationState.RemoteOnly => "Online-only",
                SyncPlaceholderHydrationState.Hydrated => "Available on this device",
                SyncPlaceholderHydrationState.Dehydrated => "Freed from this device",
                SyncPlaceholderHydrationState.HydrationFailed => "Needs attention",
                _ => "Not a virtual file",
            };
        }

        public static string GetHydrationStateDescription(SyncPlaceholderHydrationState state)
        {
            return state switch
            {
                SyncPlaceholderHydrationState.RemoteOnly => "Visible in File Explorer and downloads when opened.",
                SyncPlaceholderHydrationState.Hydrated => "Content is stored locally and stays synced.",
                SyncPlaceholderHydrationState.Dehydrated => "Visible in File Explorer and downloads again when opened.",
                SyncPlaceholderHydrationState.HydrationFailed => "Cotton Sync needs your review before virtual files can continue.",
                _ => "This item is not tracked as a Windows virtual file.",
            };
        }
    }
}
