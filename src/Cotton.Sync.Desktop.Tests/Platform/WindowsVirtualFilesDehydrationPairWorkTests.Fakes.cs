// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.LocalChanges;
using Cotton.Sync.App.Progress;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsVirtualFilesDehydrationPairWorkTests
    {
        private class RecordingSyncPairWork : ISyncPairWork
        {
            public List<SyncRunRequest> Requests { get; } = [];

            public Exception? Failure { get; init; }

            public Action<SyncRunRequest>? OnRun { get; init; }

            public Task RunOnceAsync(SyncPairSettings syncPair, CancellationToken cancellationToken = default)
            {
                Requests.Add(SyncRunRequest.Full);
                OnRun?.Invoke(SyncRunRequest.Full);
                return Task.CompletedTask;
            }

            public Task RunOnceAsync(
                SyncPairSettings syncPair,
                SyncRunRequest request,
                CancellationToken cancellationToken = default)
            {
                Requests.Add(request);
                OnRun?.Invoke(request);
                if (Failure is not null)
                {
                    return Task.FromException(Failure);
                }

                return Task.CompletedTask;
            }
        }

        private class FakeContentHasher : ILocalFileContentHasher
        {
            private readonly string _hash;

            public int Calls { get; private set; }

            public FakeContentHasher(string hash)
            {
                _hash = hash;
            }

            public Task<string> ComputeContentHashAsync(
                LocalFileSnapshot localFile,
                CancellationToken cancellationToken = default)
            {
                Calls++;
                return Task.FromResult(_hash);
            }
        }

        private record SuppressedWrite(Guid SyncPairId, string LocalRootPath, string RelativePath);

        private class RecordingLocalChangeSuppression : ILocalChangeSuppression
        {
            public List<SuppressedWrite> SuppressedWrites { get; } = [];

            public List<SuppressedWrite> SuppressedPinnedWrites { get; } = [];

            public int ProviderWriteBurstCount { get; private set; }

            public void SuppressProviderWrite(Guid syncPairId, string localRootPath, string relativePath)
            {
                SuppressedWrites.Add(new SuppressedWrite(syncPairId, localRootPath, relativePath));
            }

            public void SuppressProviderPinnedWrite(Guid syncPairId, string localRootPath, string relativePath)
            {
                SuppressedPinnedWrites.Add(new SuppressedWrite(syncPairId, localRootPath, relativePath));
            }

            public void SuppressProviderDirectoryWrite(Guid syncPairId, string localRootPath, string relativePath)
            {
                SuppressedWrites.Add(new SuppressedWrite(syncPairId, localRootPath, relativePath));
            }

            public void SuppressProviderFileCreation(Guid syncPairId, string localRootPath, string relativePath)
            {
            }

            public IDisposable SuppressProviderWriteBurst(Guid syncPairId, string localRootPath)
            {
                ProviderWriteBurstCount++;
                return NoopDisposable.Instance;
            }

            public bool ShouldSuppress(LocalSyncRootChange change)
            {
                return false;
            }
        }

        private class RecordingRunProgressPublisher : IAppRunProgressPublisher
        {
            public List<AppRunProgress> Progress { get; } = [];

            public IDisposable Subscribe(IObserver<AppRunProgress> observer)
            {
                return NoopDisposable.Instance;
            }

            public void Publish(AppRunProgress progress)
            {
                Progress.Add(progress);
            }
        }

        private class NoopDisposable : IDisposable
        {
            public static NoopDisposable Instance { get; } = new();

            public void Dispose()
            {
            }
        }

        internal class FakeCloudFilesAdapter : IWindowsCloudFilesAdapter, IWindowsCloudFilesHydrator
        {
            public List<string> DehydratedPaths { get; } = [];

            public List<string> HydratedPaths { get; } = [];

            public List<string> RestoredPaths { get; } = [];

            public List<string> FinalizedPaths { get; } = [];

            public List<string> PinnedPaths { get; } = [];

            public List<string> InSyncPaths { get; } = [];

            public bool ContentMatchesForDehydration { get; init; } = true;

            public Action<string?>? Inspecting { get; init; }

            public Action<string>? MarkingInSync { get; init; }

            public Action<string>? Dehydrating { get; init; }

            public WindowsCloudFilesPlaceholderState PlaceholderState { get; init; } =
                WindowsCloudFilesPlaceholderState.Placeholder | WindowsCloudFilesPlaceholderState.InSync;

            public List<RemoteDirectoryMaterializationRequest> CreatedDirectories { get; } = [];

            public ValueTask<bool> FinalizeTrackedDirectoryAsync(RemoteDirectoryMaterializationRequest request,
                ISyncStateStore stateStore, CancellationToken cancellationToken)
            {
                CreatedDirectories.Add(request);
                InSyncPaths.Add(request.RelativePath);
                return ValueTask.FromResult(true);
            }

            public RemoteFilePlaceholderResult CreateFilePlaceholder(RemoteFilePlaceholderRequest request)
            {
                throw new NotSupportedException();
            }

            public RemoteFilePlaceholderResult RestoreMissingFilePlaceholder(
                SyncPairSettings syncPair,
                SyncStateEntry fileState)
            {
                RestoredPaths.Add(fileState.RelativePath);
                return new RemoteFilePlaceholderResult(
                    fileState.PlaceholderIdentity,
                    SyncPlaceholderHydrationState.RemoteOnly);
            }

            public void UnregisterSyncRoot(SyncPairSettings syncPair)
            {
                throw new NotSupportedException();
            }

            public void DehydratePlaceholder(SyncPairSettings syncPair, string relativePath)
            {
                DehydratedPaths.Add(relativePath);
            }

            public Task<bool> DehydratePlaceholderIfContentMatchesAsync(
                SyncPairSettings syncPair,
                string relativePath,
                string expectedContentHash,
                Action? contentValidated,
                CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ContentMatchesForDehydration)
                {
                    return Task.FromResult(false);
                }

                contentValidated?.Invoke();
                Dehydrating?.Invoke(relativePath);
                DehydratedPaths.Add(relativePath);
                return Task.FromResult(true);
            }

            public Task HydratePlaceholderAsync(SyncPairSettings syncPair, string relativePath, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                HydratePlaceholder(syncPair, relativePath);
                return Task.CompletedTask;
            }

            public void HydratePlaceholder(SyncPairSettings syncPair, string relativePath)
            {
                Hydrating?.Invoke(relativePath);
                HydratedPaths.Add(relativePath);
            }

            public Action<string>? Hydrating { get; set; }

            public Task<RemoteFilePlaceholderResult> FinalizeUploadedFilePlaceholderAsync(
                SyncPairSettings syncPair,
                SyncStateEntry fileState,
                CancellationToken cancellationToken = default)
            {
                FinalizedPaths.Add(fileState.RelativePath);
                return Task.FromResult(new RemoteFilePlaceholderResult(
                    fileState.PlaceholderIdentity,
                    SyncPlaceholderHydrationState.Hydrated,
                    fileState.LocalSizeBytes,
                    fileState.LocalLastWriteUtc));
            }

            public void PinPlaceholder(SyncPairSettings syncPair, string relativePath)
            {
                PinnedPaths.Add(relativePath);
            }

            public void SetInSyncState(SyncPairSettings syncPair, string relativePath, bool inSync = true)
            {
                if (inSync)
                {
                    MarkingInSync?.Invoke(relativePath);
                    InSyncPaths.Add(relativePath);
                }
                else
                {
                    PendingPaths.Add(relativePath);
                }
            }

            public List<string> PendingPaths { get; } = [];

            public WindowsCloudFilesPlaceholderState GetPlaceholderState(
                SyncPairSettings syncPair,
                string? relativePath = null)
            {
                Inspecting?.Invoke(relativePath);
                return PlaceholderState;
            }

            public byte[] GetPlaceholderIdentity(SyncPairSettings syncPair, string relativePath)
            {
                return [1, 2, 3];
            }

            public WindowsCloudFilesConnection ConnectSyncRoot(
                SyncPairSettings syncPair,
                IWindowsCloudFilesCallbackHandler callbackHandler)
            {
                throw new NotSupportedException();
            }

            public void TransferData(WindowsCloudFilesTransferData transfer)
            {
                throw new NotSupportedException();
            }
        }

        private class FakeSyncStateStore : ISyncStateStore
        {
            private readonly Dictionary<string, SyncStateEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

            public int UpsertManyCallCount { get; private set; }

            public void UpsertEntry(SyncStateEntry entry)
            {
                _entries[CreateKey(entry.SyncPairId, entry.RelativePath)] = entry;
            }

            public SyncStateEntry GetRequired(Guid syncPairId, string relativePath)
            {
                return _entries[CreateKey(syncPairId.ToString("D"), relativePath)];
            }

            public Task InitializeAsync(CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task<IReadOnlyList<SyncStateEntry>> LoadPairAsync(
                string syncPairId,
                CancellationToken cancellationToken = default)
            {
                IReadOnlyList<SyncStateEntry> entries = _entries.Values
                    .Where(entry => string.Equals(entry.SyncPairId, syncPairId, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                return Task.FromResult(entries);
            }

            public async IAsyncEnumerable<SyncStateEntry> LoadPairEntriesAsync(
                string syncPairId,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                foreach (SyncStateEntry entry in _entries.Values)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.Equals(entry.SyncPairId, syncPairId, StringComparison.OrdinalIgnoreCase))
                    {
                        yield return entry;
                    }
                }

                await Task.CompletedTask.ConfigureAwait(false);
            }

            public Task<DateTime?> GetPairLastSyncedAtUtcAsync(
                string syncPairId,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult<DateTime?>(null);
            }

            public Task<SyncChangeCursor> GetChangeCursorAsync(
                string syncPairId,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(new SyncChangeCursor { SyncPairId = syncPairId });
            }

            public Task<SyncStateEntry?> GetAsync(
                string syncPairId,
                string relativePath,
                CancellationToken cancellationToken = default)
            {
                _entries.TryGetValue(CreateKey(syncPairId, relativePath), out SyncStateEntry? entry);
                return Task.FromResult(entry);
            }

            public Task UpsertAsync(SyncStateEntry entry, CancellationToken cancellationToken = default)
            {
                UpsertEntry(entry);
                return Task.CompletedTask;
            }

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
                    UpsertEntry(replacement);
                }

                return Task.CompletedTask;
            }

            public Task UpsertManyAsync(
                IReadOnlyCollection<SyncStateEntry> entries,
                CancellationToken cancellationToken = default)
            {
                UpsertManyCallCount++;
                foreach (SyncStateEntry entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    UpsertEntry(entry);
                }

                return Task.CompletedTask;
            }

            public Task SaveChangeCursorAsync(SyncChangeCursor cursor, CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task DeleteAsync(string syncPairId, string relativePath, CancellationToken cancellationToken = default)
            {
                _entries.Remove(CreateKey(syncPairId, relativePath));
                return Task.CompletedTask;
            }

            public async Task DeleteByPathPrefixAsync(string syncPairId, string relativePathPrefix, CancellationToken cancellationToken = default)
            {
                string key = SyncPath.ToKey(relativePathPrefix);
                IReadOnlyList<SyncStateEntry> entries = await LoadPairAsync(syncPairId, cancellationToken);
                foreach (SyncStateEntry entry in entries.Where(entry =>
                             SyncPath.ToKey(entry.RelativePath) == key
                             || SyncPath.ToKey(entry.RelativePath).StartsWith(key + "/", StringComparison.Ordinal)))
                {
                    await DeleteAsync(syncPairId, entry.RelativePath, cancellationToken);
                }
            }
            public Task DeletePairAsync(string syncPairId, CancellationToken cancellationToken = default)
            {
                foreach (string key in _entries
                    .Where(item => item.Value.SyncPairId.Equals(syncPairId, StringComparison.OrdinalIgnoreCase))
                    .Select(static item => item.Key)
                    .ToArray())
                {
                    _entries.Remove(key);
                }

                return Task.CompletedTask;
            }

            public Task ReplacePairAsync(
                string syncPairId,
                IReadOnlyCollection<SyncStateEntry> entries,
                CancellationToken cancellationToken = default)
            {
                foreach (string key in _entries
                    .Where(item => item.Value.SyncPairId.Equals(syncPairId, StringComparison.OrdinalIgnoreCase))
                    .Select(static item => item.Key)
                    .ToArray())
                {
                    _entries.Remove(key);
                }

                foreach (SyncStateEntry entry in entries)
                {
                    UpsertEntry(entry);
                }

                return Task.CompletedTask;
            }

            private static string CreateKey(string syncPairId, string relativePath)
            {
                return syncPairId.ToUpperInvariant() + "|" + SyncPath.ToKey(relativePath);
            }
        }
    }
}
