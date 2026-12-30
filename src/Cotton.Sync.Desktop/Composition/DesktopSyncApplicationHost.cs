// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Activities;
using Cotton.Sync.App.Auth;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.SyncApplication;
using Cotton.Sync.App.Status;
using Cotton.Sync.Remote;
using Cotton.Sdk.Auth;
using Cotton.Sdk.Nodes;
using Cotton.Sdk.Sync;

namespace Cotton.Sync.Desktop.Composition
{
    internal class DesktopSyncApplicationHost(
        ISyncApplicationService app,
        IRemoteRootResolver remoteRootResolver,
        IAppStatusPublisher statusPublisher,
        IAppActivityPublisher activityPublisher,
        ISessionRevocationPublisher sessionRevocationPublisher,
        IAppTransferProgressPublisher transferProgressPublisher,
        IAppRunProgressPublisher runProgressPublisher,
        ICottonTokenStore tokenStore,
        ICottonNodeClient nodes,
        ICottonSyncClient sync,
        HttpClient httpClient,
        Uri serverUrl,
        IAsyncDisposable? asyncResource = null,
        DesktopCompositionSnapshot? composition = null) : IDisposable, IAsyncDisposable
    {
        private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        private readonly IAsyncDisposable? _asyncResource = asyncResource;
        private bool _disposed;

        public ISyncApplicationService App { get; } = app ?? throw new ArgumentNullException(nameof(app));

        public IRemoteRootResolver RemoteRootResolver { get; } = remoteRootResolver ?? throw new ArgumentNullException(nameof(remoteRootResolver));

        public IAppStatusPublisher StatusPublisher { get; } = statusPublisher ?? throw new ArgumentNullException(nameof(statusPublisher));

        public IAppActivityPublisher ActivityPublisher { get; } = activityPublisher ?? throw new ArgumentNullException(nameof(activityPublisher));

        public ISessionRevocationPublisher SessionRevocationPublisher { get; } = sessionRevocationPublisher ?? throw new ArgumentNullException(nameof(sessionRevocationPublisher));

        public IAppTransferProgressPublisher TransferProgressPublisher { get; } = transferProgressPublisher ?? throw new ArgumentNullException(nameof(transferProgressPublisher));

        public IAppRunProgressPublisher RunProgressPublisher { get; } = runProgressPublisher ?? throw new ArgumentNullException(nameof(runProgressPublisher));

        public ICottonTokenStore TokenStore { get; } = tokenStore ?? throw new ArgumentNullException(nameof(tokenStore));

        public ICottonNodeClient Nodes { get; } = nodes ?? throw new ArgumentNullException(nameof(nodes));

        public ICottonSyncClient Sync { get; } = sync ?? throw new ArgumentNullException(nameof(sync));

        public Uri ServerUrl { get; } = serverUrl ?? throw new ArgumentNullException(nameof(serverUrl));

        internal DesktopCompositionSnapshot? Composition { get; } = composition;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (_asyncResource is not null)
                {
                    _asyncResource.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            finally
            {
                _httpClient.Dispose();
                _disposed = true;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (_asyncResource is not null)
                {
                    await _asyncResource.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                _httpClient.Dispose();
                _disposed = true;
            }
        }
    }
}
