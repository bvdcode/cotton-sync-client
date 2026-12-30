// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.State;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;

namespace Cotton.Sync.Remote
{
    internal class RemoteTreeWalk(
        RemoteTreePageReader pages,
        IRemoteTreeStreamSink sink,
        IProgress<RemoteTreeScanProgress>? progress,
        int concurrency)
    {
        private readonly Channel<RemoteCrawlFrame> _pending = Channel.CreateUnbounded<RemoteCrawlFrame>();
        private readonly RemoteTreeWalkProgress _progress = new(progress);
        private Exception? _failure;
        private int _pendingFrames;

        public async Task RunAsync(NodeDto root, CancellationToken cancellationToken)
        {
            using CancellationTokenSource stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _progress.Start();
            Enqueue(CreateFirstPageFrame(root, parentPath: string.Empty));
            await Task.WhenAll(Enumerable.Range(0, concurrency).Select(_ => ReadPendingAsync(stopping))).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (_failure is not null)
            {
                ExceptionDispatchInfo.Throw(_failure);
            }

            _progress.Complete();
        }

        private static RemoteCrawlFrame CreateFirstPageFrame(NodeDto node, string parentPath)
        {
            return new RemoteCrawlFrame(
                node,
                parentPath,
                Page: 1,
                Loaded: 0,
                ExpectedTotalCount: null,
                ObservedChildPaths: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        private async Task ReadPendingAsync(CancellationTokenSource stopping)
        {
            try
            {
                await foreach (RemoteCrawlFrame frame in _pending.Reader.ReadAllAsync(stopping.Token).ConfigureAwait(false))
                {
                    stopping.Token.ThrowIfCancellationRequested();
                    await ReadFrameAsync(frame, stopping.Token).ConfigureAwait(false);
                    if (Interlocked.Decrement(ref _pendingFrames) == 0)
                    {
                        _pending.Writer.Complete();
                    }
                }
            }
            catch (Exception exception)
            {
                Interlocked.CompareExchange(ref _failure, exception, null);
                await stopping.CancelAsync().ConfigureAwait(false);
            }
        }

        private async Task ReadFrameAsync(RemoteCrawlFrame frame, CancellationToken cancellationToken)
        {
            RemoteTreePageReadResult page = await pages.ReadAsync(frame, cancellationToken).ConfigureAwait(false);
            NodeContentDto children = page.Children;
            RemoteTreePathCollisionGuard.RegisterChildPaths(frame.ObservedChildPaths, frame.ParentPath, children);
            _progress.AddPage(page, isFirstPage: frame.Loaded == 0);
            int loaded = frame.Loaded + children.Nodes.Count + children.Files.Count;
            if (loaded < page.TotalCount)
            {
                Enqueue(frame with
                {
                    Page = frame.Page + 1,
                    Loaded = loaded,
                    ExpectedTotalCount = page.TotalCount,
                });
            }

            foreach (NodeDto childNode in children.Nodes)
            {
                string relativePath = RemoteTreePath.Combine(frame.ParentPath, childNode.Name);
                if (SyncPathIgnoreRules.ShouldIgnore(relativePath))
                {
                    continue;
                }

                await sink.AddDirectoryAsync(
                    new RemoteDirectorySnapshot { RelativePath = relativePath, Node = childNode },
                    cancellationToken).ConfigureAwait(false);
                _progress.AddDirectory(relativePath);
                Enqueue(CreateFirstPageFrame(childNode, relativePath));
            }

            foreach (NodeFileManifestDto file in children.Files)
            {
                string relativePath = RemoteTreePath.Combine(frame.ParentPath, file.Name);
                if (SyncPathIgnoreRules.ShouldIgnore(relativePath))
                {
                    continue;
                }

                await sink.AddFileAsync(
                    new RemoteFileSnapshot { RelativePath = relativePath, File = file },
                    cancellationToken).ConfigureAwait(false);
                _progress.AddFile(relativePath);
            }
        }

        private void Enqueue(RemoteCrawlFrame frame)
        {
            Interlocked.Increment(ref _pendingFrames);
            _pending.Writer.TryWrite(frame);
        }
    }
}
