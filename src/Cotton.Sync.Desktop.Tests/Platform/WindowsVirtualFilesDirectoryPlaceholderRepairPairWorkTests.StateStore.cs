using Cotton.Sync.State;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDirectoryPlaceholderRepairPairWorkTests
    {
        private partial class FakeSyncStateStore
        {
            public Task ReplacePathsAsync(
                string syncPairId,
                IReadOnlyCollection<string> sourcePaths,
                IReadOnlyCollection<SyncStateEntry> replacements,
                CancellationToken cancellationToken = default)
            {
                foreach (string sourcePath in sourcePaths)
                {
                    _entries.Remove(CreateKey(syncPairId, sourcePath));
                }

                foreach (SyncStateEntry replacement in replacements)
                {
                    replacement.SyncPairId = syncPairId;
                    _entries.Remove(CreateKey(syncPairId, replacement.RelativePath));
                    _entries[CreateKey(syncPairId, replacement.RelativePath)] = replacement;
                }

                return Task.CompletedTask;
            }
        }
    }
}
