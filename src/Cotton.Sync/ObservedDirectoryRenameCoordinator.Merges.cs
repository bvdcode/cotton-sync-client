using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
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
            var branches = conflicts.GroupBy(entry => entry.RemoteNodeId!.Value)
                .Where(group => group.Count() == 1 && !live.Contains(group.Key))
                .Select(group => group.Single())
                .GroupBy(entry => GetConflictingBranches(entry.RelativePath,
                    context.LocalDirectoriesByPath[candidates[entry.RemoteNodeId!.Value]].RelativePath))
                .ToList();
            if (branches.Count == 0)
            {
                logger.LogWarning("Folder merge could not be verified because the source identities are still present or tracked at multiple paths.");
                return confirmed;
            }

            string[] roots = branches.SelectMany(branch => new[] { branch.Key.Source, branch.Key.Target }).ToArray();
            RemoteTreeLookupSnapshot cloud = await remoteScanner.CrawlPathLookupsAsync(
                context.SyncPair.RemoteRootNodeId, roots, progress: null, context.CancellationToken).ConfigureAwait(false);
            if (cloud.RootNode.Id != context.SyncPair.RemoteRootNodeId)
            {
                logger.LogWarning("Folder merge lookup returned a different cloud root.");
                return confirmed;
            }
            string[] paths = roots.Concat(branches.SelectMany(branch => branch)
                .Select(entry => context.LocalDirectoriesByPath[candidates[entry.RemoteNodeId!.Value]].RelativePath))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            LocalTreeLookupSnapshot local = await localScanner.ScanPathMetadataLookupsAsync(
                context.SyncPair.LocalRootPath, paths, progress: null,
                includeDirectoryDescendants: false, context.CancellationToken).ConfigureAwait(false);
            live.UnionWith(cloud.DirectoriesByPath.Values.Select(folder => folder.Node.Id));
            foreach (IGrouping<(string Source, string Target), SyncStateEntry> branch in branches)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                string from = SyncPath.ToKey(branch.Key.Source);
                string to = SyncPath.ToKey(branch.Key.Target);
                if (context.LocalDirectoriesByPath.ContainsKey(from) || context.LocalFilesByPath.ContainsKey(from)
                    || context.RemoteDirectoriesByPath.ContainsKey(from) || context.RemoteFilesByPath.ContainsKey(from)
                    || local.DirectoriesByPath.ContainsKey(from) || local.FilesByPath.ContainsKey(from)
                    || cloud.DirectoriesByPath.ContainsKey(from) || cloud.FilesByPath.ContainsKey(from))
                {
                    logger.LogWarning("Folder merge source still exists at {Path}.", from);
                    continue;
                }
                if (cloud.DirectoriesByPath.GetValueOrDefault(to)?.HasCompleteChildListing != true)
                {
                    logger.LogWarning("Folder merge target is missing or not fully listed at {Path}.", to);
                    continue;
                }
                if (context.Options.Scope.LocalDeletedPaths.Any(path =>
                    IsSameOrDescendantPathKey(path, to) || IsSameOrDescendantPathKey(to, path)))
                {
                    logger.LogWarning("A pending local deletion overlaps the folder merge target {Path}.", to);
                    continue;
                }
                if (!await ContainsTrackedContentsAsync(context, cloud, branch.Key.Source, to).ConfigureAwait(false))
                {
                    continue;
                }

                foreach (SyncStateEntry source in branch)
                {
                    Guid id = source.RemoteNodeId!.Value;
                    string key = candidates[id];
                    Guid? targetId = context.DirectoryStateByPath[key].RemoteNodeId;
                    if (!live.Contains(id)
                        && local.DirectoriesByPath.TryGetValue(key, out LocalDirectorySnapshot? target)
                        && context.RemoteDirectoriesByPath.GetValueOrDefault(key)?.Node.Id == targetId
                        && cloud.DirectoriesByPath.GetValueOrDefault(key)?.Node.Id == targetId
                        && directoryIdentityReader.ReadDirectoryId(context.SyncPair, target.RelativePath) == id)
                    {
                        confirmed.Add(id);
                    }
                    else
                    {
                        logger.LogWarning("Folder merge identities could not be confirmed at {Path}. Source still in cloud: {SourceLive}.", key, live.Contains(id));
                    }
                }
            }
            return confirmed;
        }

        private async Task<bool> ContainsTrackedContentsAsync(SyncRunContext context, RemoteTreeLookupSnapshot cloud,
            string source, string target)
        {
            bool matchedFile = false;
            await foreach (SyncStateEntry entry in stateStore.LoadEntriesByPathPrefixAsync(
                context.SyncPair.SyncPairId, source, context.CancellationToken).ConfigureAwait(false))
            {
                string key = SyncPath.ToKey(ReplacePathPrefix(entry.RelativePath, source, target));
                if (entry.Kind == SyncEntryKind.Directory)
                {
                    if (cloud.DirectoriesByPath.GetValueOrDefault(key)?.HasCompleteChildListing != true)
                    {
                        logger.LogWarning("Folder merge subfolder is missing or not fully listed at {Path}.", key);
                        return false;
                    }
                    continue;
                }

                if (entry.Kind != SyncEntryKind.File || !cloud.FilesByPath.TryGetValue(key, out RemoteFileSnapshot? copy))
                {
                    logger.LogWarning("Folder merge could not find the tracked file at {Path}.", key);
                    return false;
                }
                if (copy.File.SizeBytes != entry.RemoteSizeBytes
                    || !SyncFileStateEvaluator.ContentMatches(copy.File.ContentHash, entry.RemoteContentHash))
                {
                    logger.LogWarning("Folder merge file size or content differs from the tracked copy at {Path}.", key);
                    return false;
                }
                if (!MatchesCurrentScan(context, key, copy))
                {
                    logger.LogWarning("Folder merge lookup disagrees with the current scan at {Path}.", key);
                    return false;
                }
                matchedFile = true;
            }
            if (!matchedFile)
            {
                logger.LogWarning("Folder merge has no tracked file to verify under {Path}.", source);
            }
            return matchedFile;
        }

        private static bool MatchesCurrentScan(SyncRunContext context, string key, RemoteFileSnapshot copy)
        {
            if (!context.RemoteFilesByPath.TryGetValue(key, out RemoteFileSnapshot? scanned))
            {
                return !context.Options.Scope.IsFull && !context.LocalFilesByPath.ContainsKey(key)
                    && !context.FileStateByPath.ContainsKey(key);
            }
            return scanned.File.Id == copy.File.Id && scanned.File.SizeBytes == copy.File.SizeBytes
                && SyncFileStateEvaluator.ContentMatches(scanned.File.ContentHash, copy.File.ContentHash)
                && (!context.FileStateByPath.ContainsKey(key) || context.LocalFilesByPath.ContainsKey(key));
        }
    }
}
