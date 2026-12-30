// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Remote
{
    internal class RemoteTreeCollectingSink(
        Action<RemoteDirectorySnapshot> addDirectory,
        Action<RemoteFileSnapshot> addFile) : IRemoteTreeStreamSink
    {
        private readonly object _gate = new();

        public ValueTask AddDirectoryAsync(RemoteDirectorySnapshot directory, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                addDirectory(directory);
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask AddFileAsync(RemoteFileSnapshot file, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                addFile(file);
            }

            return ValueTask.CompletedTask;
        }
    }
}
