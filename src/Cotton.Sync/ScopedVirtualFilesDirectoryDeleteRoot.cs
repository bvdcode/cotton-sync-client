// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync
{
    internal record ScopedVirtualFilesDirectoryDeleteRoot(
        string RelativePath,
        HashSet<string> DirectoryKeys,
        HashSet<string> FileKeys);
}
