// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;

namespace Cotton.Sync
{
    internal static class HeldSyncPaths
    {
        public static bool IsHeld(string key, HashSet<string> held)
        {
            ReadOnlySpan<char> remaining = key;
            while (!remaining.IsEmpty)
            {
                if (held.GetAlternateLookup<ReadOnlySpan<char>>().Contains(remaining))
                {
                    return true;
                }
                int separator = remaining.LastIndexOf('/');
                if (separator < 0)
                {
                    break;
                }
                remaining = remaining[..separator];
            }
            return false;
        }

        public static void ExcludeHeld(SyncRunContext context, HashSet<string> held)
        {
            ExcludeHeld(context.LocalDirectoriesByPath, held);
            ExcludeHeld(context.RemoteDirectoriesByPath, held);
            ExcludeHeld(context.DirectoryStateByPath, held);
            ExcludeHeld(context.LocalFilesByPath, held);
            ExcludeHeld(context.RemoteFilesByPath, held);
            ExcludeHeld(context.FileStateByPath, held);
        }

        public static IEnumerable<(string From, string To)> FindCloudMoves(SyncRunContext context)
        {
            return FindCloudMoves(context.DirectoryStateByPath, context.RemoteDirectoriesByPath,
                    state => state.RemoteNodeId, directory => directory.Node.Id)
                .Concat(FindCloudMoves(context.FileStateByPath, context.RemoteFilesByPath,
                    state => state.RemoteFileId, file => file.File.Id));
        }

        private static IEnumerable<(string From, string To)> FindCloudMoves<T>(
            Dictionary<string, SyncStateEntry> state, Dictionary<string, T> cloud,
            Func<SyncStateEntry, Guid?> storedId, Func<T, Guid> currentId)
        {
            var displaced = state.Where(item => storedId(item.Value) is Guid id
                    && (!cloud.TryGetValue(item.Key, out T? current) || currentId(current) != id))
                .ToLookup(item => storedId(item.Value)!.Value, item => item.Key);
            if (displaced.Count == 0)
            {
                yield break;
            }
            foreach ((string key, T item) in cloud)
            {
                foreach (string oldKey in displaced[currentId(item)])
                {
                    yield return (oldKey, key);
                }
            }
        }

        private static void ExcludeHeld<T>(Dictionary<string, T> entries, HashSet<string> held)
        {
            foreach (string key in entries.Keys)
            {
                if (IsHeld(key, held))
                {
                    entries.Remove(key);
                }
            }
        }
    }
}
