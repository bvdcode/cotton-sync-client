// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Nodes;

namespace Cotton.Sync.Remote
{
    /// <summary>
    /// Performs remote directory mutations for the synchronization engine.
    /// </summary>
    public interface IRemoteDirectorySynchronizer
    {
        /// <summary>
        /// Finds a remote child directory under the specified parent node.
        /// </summary>
        Task<NodeDto?> FindChildDirectoryAsync(
            Guid parentNodeId,
            string name,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates a remote child directory under the specified parent node.
        /// </summary>
        Task<NodeDto> CreateDirectoryAsync(
            Guid parentNodeId,
            string name,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Renames an existing remote directory without replacing its identity.
        /// </summary>
        Task<NodeDto> RenameDirectoryAsync(
            Guid nodeId,
            string name,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Moves a directory and its contents to another parent while preserving their identities.
        /// </summary>
        Task<NodeDto> MoveDirectoryAsync(
            Guid nodeId,
            Guid parentNodeId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes a remote directory entry.
        /// </summary>
        Task DeleteDirectoryAsync(
            Guid nodeId,
            bool skipTrash = false,
            CancellationToken cancellationToken = default);
    }
}
