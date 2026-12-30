// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;

namespace Cotton.Sync
{
    internal class SyncTreeLookups(
        Dictionary<string, LocalDirectorySnapshot> localDirectoriesByPath,
        Dictionary<string, RemoteDirectorySnapshot> remoteDirectoriesByPath,
        Dictionary<string, LocalFileSnapshot> localFilesByPath,
        Dictionary<string, RemoteFileSnapshot> remoteFilesByPath,
        NodeDto remoteRootNode)
    {
        public Dictionary<string, LocalDirectorySnapshot> LocalDirectoriesByPath { get; } = localDirectoriesByPath;

        public Dictionary<string, RemoteDirectorySnapshot> RemoteDirectoriesByPath { get; } = remoteDirectoriesByPath;

        public Dictionary<string, LocalFileSnapshot> LocalFilesByPath { get; } = localFilesByPath;

        public Dictionary<string, RemoteFileSnapshot> RemoteFilesByPath { get; } = remoteFilesByPath;

        public NodeDto RemoteRootNode { get; } = remoteRootNode;
    }
}
