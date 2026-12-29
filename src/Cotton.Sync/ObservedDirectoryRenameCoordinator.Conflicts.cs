using Cotton.Sync.Remote;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.HeldSyncPaths;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal partial class ObservedDirectoryRenameCoordinator
    {
        private async Task ResolveTrackedMovesAsync(SyncRunContext context, Dictionary<Guid, string> candidates,
            List<SyncStateEntry> sources, IDictionary<string, string> targets)
        {
            List<SyncStateEntry> conflicts = sources.Where(source =>
                context.DirectoryStateByPath.GetValueOrDefault(candidates[source.RemoteNodeId!.Value])?.RemoteNodeId is Guid otherId
                && otherId != Guid.Empty && otherId != source.RemoteNodeId).ToList();
            if (conflicts.Count == 0)
            {
                return;
            }

            HashSet<Guid> merged = await VerifyCloudMergesAsync(context, candidates, conflicts).ConfigureAwait(false);
            HashSet<string> held = new(StringComparer.OrdinalIgnoreCase);
            foreach (SyncStateEntry source in conflicts)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                Guid id = source.RemoteNodeId!.Value;
                if (merged.Contains(id))
                {
                    continue;
                }

                string key = candidates[id];
                string path = context.LocalDirectoriesByPath[key].RelativePath;
                (string from, string to) = GetConflictingBranches(source.RelativePath, path);
                logger.LogWarning("Holding folder move from {SourcePath} ({SourceId}) to {TargetPath} ({TargetId}).",
                    source.RelativePath, id, path, context.DirectoryStateByPath[key].RemoteNodeId);
                bool added = held.Add(SyncPath.ToKey(from));
                if (held.Add(SyncPath.ToKey(to)) || added)
                {
                    SyncActivityReporter.Record(context.Result, context.Options, SyncActivityKind.Skipped, to,
                        VirtualFileUserFacingCopy.CreateFolderMoveConflictMessage(from, to), requiresUserAction: true);
                }
            }
            if (held.Count != 0)
            {
                IncludeRelatedMoves(context, sources, candidates, held);
            }

            foreach (SyncStateEntry source in conflicts)
            {
                Guid id = source.RemoteNodeId!.Value;
                string key = candidates[id];
                if (!merged.Contains(id) || IsHeld(key, held))
                {
                    continue;
                }

                string sourceKey = SyncPath.ToKey(source.RelativePath);
                await stateStore.DeleteAsync(context.SyncPair.SyncPairId, source.RelativePath, context.CancellationToken)
                    .ConfigureAwait(false);
                context.DirectoryStateByPath.Remove(sourceKey);
                targets.Remove(sourceKey);
                logger.LogInformation("Confirmed cloud folder merge from {SourcePath} into {TargetPath}.",
                    source.RelativePath, context.LocalDirectoriesByPath[key].RelativePath);
            }

            sources.RemoveAll(entry => merged.Contains(entry.RemoteNodeId!.Value)
                || IsHeld(candidates[entry.RemoteNodeId.Value], held));
            if (held.Count == 0)
            {
                return;
            }
            foreach (string source in targets.Keys.Where(key => IsHeld(key, held)).ToArray())
            {
                targets.Remove(source);
            }

            ExcludeHeld(context, held);
        }

        private static (string Source, string Target) GetConflictingBranches(string source, string target)
        {
            while (source.Contains('/') && target.Contains('/'))
            {
                string from = GetParentPath(source);
                string to = GetParentPath(target);
                if (!string.Equals(GetFileName(source), GetFileName(target), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(GetFileName(from), GetFileName(to), StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                source = from;
                target = to;
            }
            return (source, target);
        }

        private static void IncludeRelatedMoves(SyncRunContext context, List<SyncStateEntry> sources,
            Dictionary<Guid, string> candidates, HashSet<string> held)
        {
            List<(string From, string To)> moves = context.Options.Scope.LocalRenames
                .Select(rename => (SyncPath.ToKey(rename.SourcePath), SyncPath.ToKey(rename.TargetPath))).ToList();
            moves.AddRange(sources.Select(source => (SyncPath.ToKey(source.RelativePath), candidates[source.RemoteNodeId!.Value])));
            foreach ((string key, RemoteDirectorySnapshot folder) in context.RemoteDirectoriesByPath)
            {
                if (candidates.TryGetValue(folder.Node.Id, out string? to))
                {
                    moves.Add((key, to));
                }
            }
            moves.AddRange(FindCloudMoves(context));
            int previousCount;
            do
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                previousCount = held.Count;
                HashSet<string> ancestors = new(StringComparer.OrdinalIgnoreCase);
                foreach (string root in held.ToArray())
                {
                    for (string parent = GetParentPath(root); parent.Length > 0; parent = GetParentPath(parent))
                    {
                        ancestors.Add(parent);
                        if (!context.LocalDirectoriesByPath.ContainsKey(parent)
                            || !context.RemoteDirectoriesByPath.TryGetValue(parent, out RemoteDirectorySnapshot? remote)
                            || context.DirectoryStateByPath.GetValueOrDefault(parent)?.RemoteNodeId != remote.Node.Id)
                        {
                            held.Add(parent);
                        }
                    }
                }
                foreach ((string from, string to) in moves)
                {
                    bool fromHeld = IsHeld(from, held);
                    bool toHeld = IsHeld(to, held);
                    if (fromHeld || toHeld || ancestors.Contains(from) || ancestors.Contains(to))
                    {
                        if (!fromHeld)
                        {
                            held.Add(from);
                        }
                        if (!toHeld)
                        {
                            held.Add(to);
                        }
                    }
                }
            }
            while (previousCount != held.Count);
        }
    }
}
