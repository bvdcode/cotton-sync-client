// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Nodes;
using Cotton.Sdk.Nodes;
using Cotton.Sync;

namespace Cotton.Sync.Remote
{
    /// <summary>
    /// Crawls remote Cotton folders through the SDK node API.
    /// </summary>
    public class RemoteTreeCrawler : IRemoteTreeLookupCrawler, IRemotePathLookupCrawler, IRemoteTreeStreamingCrawler
    {
        private const int DefaultPageSize = 500;
        private const int DefaultConcurrency = 8;
        private readonly ICottonNodeClient _nodes;
        private readonly RemoteTreePageReader _pages;
        private readonly RemoteTreePathLookupCrawler _pathLookup;
        private readonly int _concurrency;

        /// <summary>
        /// Initializes a new instance of the <see cref="RemoteTreeCrawler" /> class.
        /// </summary>
        public RemoteTreeCrawler(
            ICottonNodeClient nodes,
            int pageSize = DefaultPageSize,
            int concurrency = DefaultConcurrency)
        {
            ArgumentNullException.ThrowIfNull(nodes);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrency);
            _nodes = nodes;
            _concurrency = concurrency;
            _pages = new RemoteTreePageReader(nodes, pageSize);
            _pathLookup = new RemoteTreePathLookupCrawler(nodes, _pages);
        }

        /// <inheritdoc />
        public async Task<RemoteTreeSnapshot> CrawlAsync(Guid rootNodeId, CancellationToken cancellationToken = default)
        {
            return await CrawlAsync(rootNodeId, progress: null, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RemoteTreeSnapshot> CrawlAsync(
            Guid rootNodeId,
            IProgress<RemoteTreeScanProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            RemoteTreeSnapshot snapshot = new RemoteTreeSnapshot();
            snapshot.RootNode = await CrawlStreamingAsync(
                    rootNodeId,
                    new RemoteTreeCollectingSink(snapshot.Directories.Add, snapshot.Files.Add),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
            snapshot.Directories.Sort((left, right) => string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase));
            snapshot.Files.Sort((left, right) => string.Compare(left.RelativePath, right.RelativePath, StringComparison.OrdinalIgnoreCase));
            return snapshot;
        }

        /// <inheritdoc />
        public async Task<RemoteTreeLookupSnapshot> CrawlLookupsAsync(
            Guid rootNodeId,
            IProgress<RemoteTreeScanProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            RemoteTreeLookupSnapshot snapshot = new RemoteTreeLookupSnapshot();
            snapshot.RootNode = await CrawlStreamingAsync(rootNodeId, CreateSink(snapshot), progress, cancellationToken)
                .ConfigureAwait(false);
            return snapshot;
        }

        /// <inheritdoc />
        public async Task<NodeDto> CrawlStreamingAsync(
            Guid rootNodeId,
            IRemoteTreeStreamSink sink,
            IProgress<RemoteTreeScanProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(sink);
            NodeDto root = await _nodes.GetAsync(rootNodeId, cancellationToken).ConfigureAwait(false);
            RemoteTreeWalk walk = new(_pages, sink, progress, _concurrency);
            await walk.RunAsync(root, cancellationToken).ConfigureAwait(false);
            return root;
        }

        /// <inheritdoc />
        public async Task<RemoteTreeLookupSnapshot> CrawlPathLookupsAsync(
            Guid rootNodeId,
            IReadOnlyCollection<string> relativePaths,
            IProgress<RemoteTreeScanProgress>? progress,
            CancellationToken cancellationToken = default)
        {
            return await _pathLookup.CrawlAsync(rootNodeId, relativePaths, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        private static RemoteTreeCollectingSink CreateSink(RemoteTreeLookupSnapshot snapshot)
        {
            return new RemoteTreeCollectingSink(
                directory => SyncPathLookup.Add(snapshot.DirectoriesByPath, directory, static item => item.RelativePath),
                file => SyncPathLookup.Add(snapshot.FilesByPath, file, static item => item.RelativePath));
        }
    }
}
