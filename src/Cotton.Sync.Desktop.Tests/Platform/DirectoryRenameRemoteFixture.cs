// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    internal class DirectoryRenameRemoteFixture(NodeDto root) :
        IRemoteTreeCrawler, IRemotePathLookupCrawler, IRemoteDirectorySynchronizer, IRemoteFileSynchronizer
    {
        private readonly Dictionary<string, NodeDto> _directories = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, NodeFileManifestDto> _files = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string path, NodeFileManifestDto file) => _files.Add(path, file);

        public int Creates { get; private set; }
        public int Deletes { get; private set; }
        public int Renames { get; private set; }

        public Task<RemoteTreeSnapshot> CrawlAsync(Guid rootNodeId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new RemoteTreeSnapshot
            {
                RootNode = root,
                Directories = _directories.Select(entry => new RemoteDirectorySnapshot
                {
                    RelativePath = entry.Key,
                    Node = entry.Value,
                }).ToList(),
                Files = _files.Select(entry => new RemoteFileSnapshot
                {
                    RelativePath = entry.Key,
                    File = entry.Value,
                }).ToList(),
            });
        }

        public Task<NodeDto?> FindChildDirectoryAsync(Guid parentNodeId, string name,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_directories.Values.SingleOrDefault(node =>
                node.ParentId == parentNodeId && node.Name == name));
        }

        public Task<RemoteTreeLookupSnapshot> CrawlPathLookupsAsync(Guid rootNodeId,
            IReadOnlyCollection<string> relativePaths, IProgress<RemoteTreeScanProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RemoteTreeLookupSnapshot snapshot = new() { RootNode = root };
            foreach ((string path, NodeDto node) in _directories)
            {
                snapshot.DirectoriesByPath.Add(SyncPath.ToKey(path),
                    new RemoteDirectorySnapshot { RelativePath = path, Node = node });
            }

            foreach ((string path, NodeFileManifestDto file) in _files)
            {
                snapshot.FilesByPath.Add(SyncPath.ToKey(path),
                    new RemoteFileSnapshot { RelativePath = path, File = file });
            }

            return Task.FromResult(snapshot);
        }

        public Task<NodeDto> CreateDirectoryAsync(Guid parentNodeId, string name,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string parentPath = parentNodeId == root.Id
                ? string.Empty
                : _directories.Single(entry => entry.Value.Id == parentNodeId).Key + "/";
            NodeDto node = new()
            {
                Id = Guid.NewGuid(), ParentId = parentNodeId, Name = name,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            };
            _directories.Add(parentPath + name, node);
            Creates++;
            return Task.FromResult(node);
        }

        public Task<NodeDto> RenameDirectoryAsync(Guid nodeId, string name,
            CancellationToken cancellationToken = default)
        {
            NodeDto node = _directories.Values.Single(child => child.Id == nodeId);
            return RelocateDirectoryAsync(nodeId, node.ParentId!.Value, name, cancellationToken);
        }

        public Task<NodeDto> MoveDirectoryAsync(Guid nodeId, Guid parentNodeId,
            CancellationToken cancellationToken = default)
        {
            NodeDto node = _directories.Values.Single(child => child.Id == nodeId);
            return RelocateDirectoryAsync(nodeId, parentNodeId, node.Name, cancellationToken);
        }

        private Task<NodeDto> RelocateDirectoryAsync(Guid nodeId, Guid parentNodeId, string name,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KeyValuePair<string, NodeDto> source = _directories.Single(entry => entry.Value.Id == nodeId);
            string parentPath = parentNodeId == root.Id ? string.Empty
                : _directories.Single(entry => entry.Value.Id == parentNodeId).Key + "/";
            _directories.Remove(source.Key);
            NodeDto renamed = new()
            {
                Id = source.Value.Id, ParentId = parentNodeId, Name = name,
                CreatedAt = source.Value.CreatedAt, UpdatedAt = DateTime.UtcNow,
            };
            _directories.Add(parentPath + name, renamed);
            foreach ((string path, NodeDto node) in _directories
                         .Where(entry => entry.Key.StartsWith(source.Key + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                _directories.Remove(path);
                _directories.Add(parentPath + name + path[source.Key.Length..], node);
            }
            foreach ((string path, NodeFileManifestDto file) in _files
                         .Where(entry => entry.Key.StartsWith(source.Key + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                _files.Remove(path);
                _files.Add(parentPath + name + path[source.Key.Length..], file);
            }
            Renames++;
            return Task.FromResult(renamed);
        }

        public Task DeleteDirectoryAsync(Guid nodeId, bool skipTrash = false,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _directories.Remove(_directories.Single(entry => entry.Value.Id == nodeId).Key);
            Deletes++;
            return Task.CompletedTask;
        }

        public Task<NodeFileManifestDto> UploadFileAsync(Guid rootNodeId, string relativePath,
            LocalFileSnapshot localFile, NodeFileManifestDto? existingRemoteFile = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DownloadFileAsync(Guid nodeFileId, Stream destination,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<NodeFileManifestDto> MoveFileAsync(Guid rootNodeId, string relativePath,
            NodeFileManifestDto existingRemoteFile, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteFileAsync(Guid nodeFileId, bool skipTrash = false, string? expectedETag = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
