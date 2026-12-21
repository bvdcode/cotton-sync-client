// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync
{
    /// <summary>
    /// Identifies a pass whose only outstanding issue is an unconfirmed local change to online-only files.
    /// </summary>
    public class MissingOnlineOnlyFilesException : SyncActionRequiredException
    {
        public MissingOnlineOnlyFilesException(IReadOnlyList<string> paths)
            : this(SyncRunScope.ForMissingOnlineOnlyFiles(paths))
        {
        }

        private MissingOnlineOnlyFilesException(SyncRunScope scope)
            : base(VirtualFileUserFacingCopy.CreateMissingOnlineOnlyMessage(scope.MissingOnlineOnlyPaths))
        {
            Paths = scope.MissingOnlineOnlyPaths;
        }

        public IReadOnlyList<string> Paths { get; }
    }
}
