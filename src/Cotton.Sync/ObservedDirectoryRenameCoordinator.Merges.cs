using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal partial class ObservedDirectoryRenameCoordinator
    {
        private async Task<HashSet<Guid>> VerifyCloudMergesAsync(SyncRunContext context,
            Dictionary<Guid, string> candidates, List<SyncStateEntry> conflicts)
        {
            HashSet<Guid> confirmed = [];
            if (localScanner is null || remoteScanner is null || directoryIdentityReader is null)
            {
                return confirmed;
            }

            HashSet<Guid> live = context.RemoteDirectoriesByPath.Values.Select(folder => folder.Node.Id).ToHashSet();
            List<SyncStateEntry> missing = conflicts.GroupBy(entry => entry.RemoteNodeId!.Value)
                .Where(group => group.Count() == 1 && !live.Contains(group.Key))
                .Select(group => group.Single()).ToList();
            if (missing.Count == 0)
            {
                return confirmed;
            }

            string[] paths = missing.SelectMany(entry => new[]
            {
                entry.RelativePath,
                context.LocalDirectoriesByPath[candidates[entry.RemoteNodeId!.Value]].RelativePath,
            }).ToArray();
            RemoteTreeLookupSnapshot cloud = await remoteScanner.CrawlPathLookupsAsync(
                context.SyncPair.RemoteRootNodeId, paths, progress: null, context.CancellationToken).ConfigureAwait(false);
            LocalTreeLookupSnapshot local = await localScanner.ScanPathMetadataLookupsAsync(
                context.SyncPair.LocalRootPath, paths, progress: null,
                includeDirectoryDescendants: false, context.CancellationToken).ConfigureAwait(false);
            live.UnionWith(cloud.DirectoriesByPath.Values.Select(folder => folder.Node.Id));
            foreach (SyncStateEntry source in missing)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                Guid id = source.RemoteNodeId!.Value;
                string from = SyncPath.ToKey(source.RelativePath);
                string to = candidates[id];
                Guid? targetId = context.DirectoryStateByPath[to].RemoteNodeId;
                if (live.Contains(id) || cloud.RootNode.Id != context.SyncPair.RemoteRootNodeId
                    || context.LocalDirectoriesByPath.ContainsKey(from) || context.LocalFilesByPath.ContainsKey(from)
                    || context.RemoteDirectoriesByPath.ContainsKey(from) || context.RemoteFilesByPath.ContainsKey(from)
                    || local.DirectoriesByPath.ContainsKey(from) || local.FilesByPath.ContainsKey(from)
                    || cloud.DirectoriesByPath.ContainsKey(from) || cloud.FilesByPath.ContainsKey(from)
                    || !local.DirectoriesByPath.TryGetValue(to, out LocalDirectorySnapshot? target)
                    || context.RemoteDirectoriesByPath.GetValueOrDefault(to)?.Node.Id != targetId
                    || cloud.DirectoriesByPath.GetValueOrDefault(to)?.Node.Id != targetId
                    || context.Options.Scope.LocalDeletedPaths.Any(path =>
                        IsSameOrDescendantPathKey(path, to) || IsSameOrDescendantPathKey(to, path)))
                {
                    continue;
                }

                if (await ContainsTrackedContentsAsync(context, cloud, source, to).ConfigureAwait(false)
                    && directoryIdentityReader.ReadDirectoryId(context.SyncPair, target.RelativePath) == id)
                {
                    confirmed.Add(id);
                }
            }
            return confirmed;
        }

        private async Task<bool> ContainsTrackedContentsAsync(SyncRunContext context, RemoteTreeLookupSnapshot cloud,
            SyncStateEntry source, string target)
        {
            bool matchedFile = false;
            await foreach (SyncStateEntry entry in stateStore.LoadEntriesByPathPrefixAsync(
                context.SyncPair.SyncPairId, source.RelativePath, context.CancellationToken).ConfigureAwait(false))
            {
                string key = SyncPath.ToKey(ReplacePathPrefix(entry.RelativePath, source.RelativePath, target));
                if (entry.Kind == SyncEntryKind.Directory)
                {
                    if (cloud.DirectoriesByPath.GetValueOrDefault(key)?.HasCompleteChildListing != true)
                    {
                        return false;
                    }
                    continue;
                }

                if (entry.Kind != SyncEntryKind.File || !cloud.FilesByPath.TryGetValue(key, out RemoteFileSnapshot? copy)
                    || copy.File.SizeBytes != entry.RemoteSizeBytes
                    || !SyncFileStateEvaluator.ContentMatches(copy.File.ContentHash, entry.RemoteContentHash)
                    || !context.RemoteFilesByPath.TryGetValue(key, out RemoteFileSnapshot? scanned)
                    || scanned.File.Id != copy.File.Id || scanned.File.SizeBytes != copy.File.SizeBytes
                    || !SyncFileStateEvaluator.ContentMatches(scanned.File.ContentHash, copy.File.ContentHash)
                    || (context.FileStateByPath.ContainsKey(key) && !context.LocalFilesByPath.ContainsKey(key)))
                {
                    return false;
                }
                matchedFile = true;
            }
            return matchedFile;
        }
    }
}
