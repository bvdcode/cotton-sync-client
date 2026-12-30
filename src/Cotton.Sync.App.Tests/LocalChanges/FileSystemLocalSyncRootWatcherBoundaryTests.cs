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
                await File.WriteAllTextAsync(Path.Combine(outside, "outside.txt"), "outside");
                await Task.Delay(TimeSpan.FromMilliseconds(350));

                Assert.That(observed.Task.IsCompleted, Is.False);
            }
            finally
            {
                await watcher.DisposeAsync();
                Directory.Delete(parent, recursive: true);
            }
        }

        [Test]
        public async Task StartAsync_PublishesChangesInsideNestedSubpath()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-local-watcher-subpath", Guid.NewGuid().ToString("N"));
            string nested = Path.Combine(root, "nested");
            Directory.CreateDirectory(nested);
            string changedPath = Path.Combine(nested, "inside.txt");
            FileSystemLocalSyncRootWatcher watcher = new(Guid.NewGuid(), root);
            TaskCompletionSource<LocalSyncRootChange> observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, change) =>
            {
                if (string.Equals(change.FullPath, changedPath, StringComparison.OrdinalIgnoreCase)
                    && change.Kind is LocalSyncRootChangeKind.Created or LocalSyncRootChangeKind.Changed)
                {
                    observed.TrySetResult(change);
                }
            };

            try
            {
                await watcher.StartAsync();
                await File.WriteAllTextAsync(changedPath, "inside");

                LocalSyncRootChange change = await observed.Task.WaitAsync(TestTimeouts.Completion);

                Assert.That(change.FullPath, Is.EqualTo(changedPath));
            }
            finally
            {
                await watcher.DisposeAsync();
                Directory.Delete(root, recursive: true);
            }
        }

        [Test]
        public async Task StartAsync_PublishesLastWriteTimeChanges()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-local-watcher-modtime", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string changedPath = Path.Combine(root, "modtime.txt");
            await File.WriteAllTextAsync(changedPath, "content");
            FileSystemLocalSyncRootWatcher watcher = new(Guid.NewGuid(), root);
            TaskCompletionSource observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, change) =>
            {
                if (string.Equals(change.FullPath, changedPath, StringComparison.OrdinalIgnoreCase)
                    && change.Kind == LocalSyncRootChangeKind.Changed)
                {
                    observed.TrySetResult();
                }
            };

            try
            {
                await watcher.StartAsync();
                File.SetLastWriteTimeUtc(changedPath, DateTime.UtcNow.AddMinutes(1));

                await observed.Task.WaitAsync(TestTimeouts.Completion);

                Assert.That(observed.Task.IsCompletedSuccessfully, Is.True);
            }
            finally
            {
                await watcher.DisposeAsync();
                Directory.Delete(root, recursive: true);
            }
        }

        [Test]
        public async Task StartAsync_PublishesTruncateChanges()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-local-watcher-truncate", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string changedPath = Path.Combine(root, "truncate.txt");
            await File.WriteAllTextAsync(changedPath, "content to truncate");
            FileSystemLocalSyncRootWatcher watcher = new(Guid.NewGuid(), root);
            TaskCompletionSource observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += (_, change) =>
            {
                if (string.Equals(change.FullPath, changedPath, StringComparison.OrdinalIgnoreCase)
                    && change.Kind == LocalSyncRootChangeKind.Changed)
                {
                    observed.TrySetResult();
                }
            };

            try
            {
                await watcher.StartAsync();
                await using (FileStream stream = new(changedPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    stream.SetLength(0);
                }

                await observed.Task.WaitAsync(TestTimeouts.Completion);

                Assert.That(new FileInfo(changedPath).Length, Is.EqualTo(0));
            }
            finally
            {
                await watcher.DisposeAsync();
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
