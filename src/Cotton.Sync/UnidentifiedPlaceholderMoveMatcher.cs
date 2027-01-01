// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.State;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal static class UnidentifiedPlaceholderMoveMatcher
    {
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        public static IReadOnlyList<OnlineOnlyPlaceholderMoveMatch> FindUnambiguous(
            SyncRunOptions options,
            IReadOnlySet<string> scopedKeys,
            IReadOnlyList<OnlineOnlyPlaceholderMoveSource> sources,
            IReadOnlyList<OnlineOnlyPlaceholderMoveTarget> targets)
        {
            List<OnlineOnlyPlaceholderMoveMatch> matches = [];
            foreach (OnlineOnlyPlaceholderMoveSource source in sources)
            {
                OnlineOnlyPlaceholderMoveTarget[] matchingTargets = targets
                    .Where(target => CanCoalesce(
                        source.State,
                        source.Remote.File,
                        target.Local,
                        IsScopedRename(
                            options,
                            scopedKeys,
                            source.SourceKey,
                            target.TargetKey,
                            source.State.RelativePath,
                            target.Local.RelativePath)))
                    .ToArray();
                if (matchingTargets.Length != 1)
                {
                    continue;
                }

                OnlineOnlyPlaceholderMoveTarget target = matchingTargets[0];
                int matchingSourceCount = sources.Count(
                    candidate => CanCoalesce(
                        candidate.State,
                        candidate.Remote.File,
                        target.Local,
                        IsScopedRename(
                            options,
                            scopedKeys,
                            candidate.SourceKey,
                            target.TargetKey,
                            candidate.State.RelativePath,
                            target.Local.RelativePath)));
                if (matchingSourceCount == 1)
                {
                    matches.Add(new OnlineOnlyPlaceholderMoveMatch(
                        source.SourceKey,
                        source.State,
                        source.Remote,
                        target.TargetKey,
                        target.Local));
                }
            }

            return matches;
        }

        private static bool CanCoalesce(
            SyncStateEntry sourceState,
            NodeFileManifestDto remoteFile,
            LocalFileSnapshot target,
            bool allowChangedFileName)
        {
            return (allowChangedFileName
                    || string.Equals(
                        Path.GetFileName(sourceState.RelativePath),
                        Path.GetFileName(target.RelativePath),
                        StringComparison.OrdinalIgnoreCase))
                && VirtualFilesPlaceholderAdoptionPolicy.CanAdopt(target, remoteFile);
        }

        private static bool IsScopedRename(
            SyncRunOptions options,
            IReadOnlySet<string> scopedKeys,
            string sourceKey,
            string targetKey,
            string sourcePath,
            string targetPath)
        {
            return !options.Scope.IsFull
                && scopedKeys.Contains(sourceKey)
                && scopedKeys.Contains(targetKey)
                && PathComparer.Equals(
                    GetParentPath(sourcePath),
                    GetParentPath(targetPath));
        }
    }
}
