// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using static Cotton.Sync.SyncPathOperations;

namespace Cotton.Sync
{
    internal static class LocalRenameTargetResolver
    {
        public static IReadOnlyDictionary<string, string> Resolve(
            IEnumerable<KeyValuePair<string, SyncStateEntry>> sources,
            IReadOnlyList<LocalPathRename> renames,
            bool includeDescendants = false)
        {
            if (renames.Count == 0)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            Dictionary<string, string> originsByCurrentPath = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> targetsByOrigin = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, SyncStateEntry> source in sources)
            {
                originsByCurrentPath[source.Key] = source.Key;
            }

            foreach (LocalPathRename rename in renames)
            {
                string sourceKey = SyncPath.ToKey(rename.SourcePath);
                string targetKey = SyncPath.ToKey(rename.TargetPath);
                if (!originsByCurrentPath.Remove(sourceKey, out string? origin))
                {
                    continue;
                }

                if (originsByCurrentPath.Remove(targetKey, out string? displacedOrigin))
                {
                    targetsByOrigin.Remove(displacedOrigin);
                }

                originsByCurrentPath[targetKey] = origin;
                targetsByOrigin[origin] = targetKey;
                if (includeDescendants)
                {
                    RebaseDescendants(originsByCurrentPath, targetsByOrigin, sourceKey, targetKey);
                }
            }

            return targetsByOrigin;
        }

        private static void RebaseDescendants(Dictionary<string, string> originsByCurrentPath,
            Dictionary<string, string> targetsByOrigin, string sourceKey, string targetKey)
        {
            string prefix = sourceKey + "/";
            foreach (string path in originsByCurrentPath.Keys
                         .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                string childOrigin = originsByCurrentPath[path];
                string childTarget = ReplacePathPrefix(path, sourceKey, targetKey);
                originsByCurrentPath.Remove(path);
                originsByCurrentPath[childTarget] = childOrigin;
                if (targetsByOrigin.ContainsKey(childOrigin))
                {
                    targetsByOrigin[childOrigin] = childTarget;
                }
            }
        }
    }
}
