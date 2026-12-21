// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync
{
    /// <summary>
    /// Represents one synchronization action or decision.
    /// </summary>
    public class SyncActivity
    {
        /// <summary>
        /// Gets or sets the activity kind.
        /// </summary>
        public SyncActivityKind Kind { get; set; }

        /// <summary>
        /// Gets or sets the normalized relative path associated with the activity.
        /// </summary>
        public string RelativePath { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets optional user-displayable details.
        /// </summary>
        public string? Details { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the activity blocked sync until the user reviews it.
        /// </summary>
        public bool RequiresUserAction { get; set; }

        internal bool IsMissingOnlineOnlyFile { get; init; }

        /// <summary>
        /// Records an unresolved path without treating its absence as a delete event.
        /// </summary>
        public static SyncActivity MissingOnlineOnlyFile(string relativePath)
        {
            return new SyncActivity
            {
                Kind = SyncActivityKind.Skipped,
                RelativePath = SyncPath.Normalize(relativePath),
                Details = VirtualFileUserFacingCopy.RemoteOnlyLocalChangeRequiresActionMessage,
                RequiresUserAction = true,
                IsMissingOnlineOnlyFile = true,
            };
        }
    }
}
