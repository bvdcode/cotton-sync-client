// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Shell
{
    internal static partial class DesktopActionRequiredMessageResolver
    {
        public static string FromSyncPairStatus(DesktopSyncPairStatusSnapshot pair)
        {
            return RequiresUserAction(pair)
                ? Normalize(pair.LastError) ?? GenericSyncErrorMessage
                : string.Empty;
        }

        internal static bool RequiresUserAction(DesktopSyncPairStatusSnapshot pair)
        {
            return pair.Status == "Error"
                || (pair.Status is "Scanning" or "Syncing" && !string.IsNullOrWhiteSpace(pair.LastError));
        }

        internal static string GetIssueTitle(string? message)
        {
            if (VirtualFileUserFacingCopy.IsDehydrationIncompleteMessage(message))
            {
                return VirtualFileUserFacingCopy.CloudFilesDehydrationIncompleteTitle;
            }

            return VirtualFileUserFacingCopy.IsCloudFilesIncompleteMessage(message)
                ? "Sync incomplete"
                : "Action required";
        }
    }
}
