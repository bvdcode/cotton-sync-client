// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Collections.Concurrent;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal class AppliedFolderMoves
    {
        private const int MaximumMovesPerPair = 1024;
        private readonly ConcurrentDictionary<string, ConcurrentQueue<LocalPathRename>> _movesByPair = new(StringComparer.Ordinal);

        public void Record(string syncPairId, string sourcePath, string targetPath)
        {
            ConcurrentQueue<LocalPathRename> moves = _movesByPair.GetOrAdd(syncPairId, static _ => []);
            moves.Enqueue(new LocalPathRename(sourcePath, targetPath));
            while (moves.Count > MaximumMovesPerPair)
            {
                moves.TryDequeue(out _);
            }
        }

        public IReadOnlyCollection<string> FindLaterPaths(string syncPairId, string folderPath)
        {
            if (!_movesByPair.TryGetValue(syncPairId, out ConcurrentQueue<LocalPathRename>? moves))
            {
                return [];
            }

            HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase) { folderPath };
            foreach (LocalPathRename move in moves)
            {
                string[] moved = paths.Where(path => IsSameOrDescendantPathKey(path, move.SourcePath))
                    .Select(path => ReplacePathPrefix(path, move.SourcePath, move.TargetPath)).ToArray();
                paths.UnionWith(moved);
            }

            paths.Remove(folderPath);
            return paths;
        }
    }
}
