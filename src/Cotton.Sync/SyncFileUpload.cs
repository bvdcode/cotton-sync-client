// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;

namespace Cotton.Sync
{
    internal record SyncFileUpload(
        LocalFileSnapshot Local,
        SyncFileUploadProgress Progress,
        Task<bool> IsNewContent,
        Task<NodeFileManifestDto?> Uploading);
}
