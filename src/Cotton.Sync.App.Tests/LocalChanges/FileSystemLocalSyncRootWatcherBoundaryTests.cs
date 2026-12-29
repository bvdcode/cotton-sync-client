// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;

namespace Cotton.Sync.App.Tests.LocalChanges
{
    public class FileSystemLocalSyncRootWatcherBoundaryTests
    {
        [Test]
        public async Task StartAsync_DoesNotPublishChangesOutsideRoot()
        {
            string parent = Path.Combine(Path.GetTempPath(), "cotton-local-watcher-boundary", Guid.NewGuid().ToString("N"));
            string root = Path.Combine(parent, "root");
            string outside = Path.Combine(parent, "outside");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);
            FileSystemLocalSyncRootWatcher watcher = new(Guid.NewGuid(), root);
            TaskCompletionSource observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, _) => observed.TrySetResult();

            try
            {
                await watcher.StartAsync();
                File.WriteAllText(Path.Combine(outside, "outside.txt"), "outside");
                await Task.Delay(TimeSpan.FromMilliseconds(350));

                Assert.That(observed.Task.IsCompleted, Is.False);
            }
            finally
            {
                await watcher.DisposeAsync();
                Directory.Delete(parent, recursive: true);
            }
        }
    }
}
