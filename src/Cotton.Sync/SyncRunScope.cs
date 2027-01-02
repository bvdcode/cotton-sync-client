// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;

namespace Cotton.Sync
{
    /// <summary>
    /// Defines the filesystem surface that a sync pass must reconcile.
    /// </summary>
    public class SyncRunScope
    {
        /// <summary>
        /// Limits the number of exact paths carried into a read-only recheck.
        /// </summary>
        public const int MaximumMissingOnlineOnlyPaths = 4_096;

        private readonly HashSet<string> _localChangedPathKeys;
        private SyncRunScope(
            bool isFull,
            IReadOnlyList<string> localChangedPaths,
            IReadOnlyList<string> localDeletedPaths,
            IReadOnlyList<LocalPathRename> localRenames)
        {
            IsFull = isFull;
            LocalChangedPaths = localChangedPaths;
            LocalDeletedPaths = localDeletedPaths;
            LocalRenames = localRenames;
            _localChangedPathKeys = new HashSet<string>(localChangedPaths, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gets a scope that reconciles the whole sync pair.
        /// </summary>
        public static SyncRunScope Full { get; } = new(true, Array.Empty<string>(), Array.Empty<string>(), []);

        /// <summary>
        /// Gets a value indicating whether the run must reconcile the whole sync pair.
        /// </summary>
        public bool IsFull { get; }

        /// <summary>
        /// Gets normalized local relative paths that triggered this pass.
        /// </summary>
        public IReadOnlyList<string> LocalChangedPaths { get; }

        /// <summary>
        /// Gets normalized local relative paths that were deleted by a local filesystem event.
        /// </summary>
        public IReadOnlyList<string> LocalDeletedPaths { get; }

        /// <summary>
        /// Gets observed renames in filesystem event order.
        /// </summary>
        public IReadOnlyList<LocalPathRename> LocalRenames { get; }

        /// <summary>
        /// Gets paths that require a metadata check without any local change or delete evidence.
        /// </summary>
        public IReadOnlyList<string> MissingOnlineOnlyPaths { get; private init; } = [];

        /// <summary>
        /// Creates a read-only check of previously missing online-only files.
        /// </summary>
        public static SyncRunScope ForMissingOnlineOnlyFiles(IEnumerable<string> relativePaths)
        {
            ArgumentNullException.ThrowIfNull(relativePaths);
            string[] paths = relativePaths.Select(SyncPath.Normalize)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaximumMissingOnlineOnlyPaths + 1)
                .ToArray();
            if (paths.Length is 0 or > MaximumMissingOnlineOnlyPaths || paths.Any(SyncPathIgnoreRules.ShouldIgnore))
            {
                throw new ArgumentException("A recheck requires a bounded set of tracked file paths.", nameof(relativePaths));
            }

            return new SyncRunScope(false, [], [], []) { MissingOnlineOnlyPaths = paths };
        }

        /// <summary>
        /// Creates a full reconcile that retains observed local renames.
        /// </summary>
        public static SyncRunScope ForFull(IEnumerable<LocalPathRename> localRenames)
        {
            return ForFull([], [], localRenames);
        }

        /// <summary>
        /// Creates a full reconcile that retains observed local changes, deletions and renames.
        /// </summary>
        public static SyncRunScope ForFull(
            IEnumerable<string> localChangedPaths,
            IEnumerable<string> localDeletedPaths,
            IEnumerable<LocalPathRename> localRenames)
        {
            ArgumentNullException.ThrowIfNull(localChangedPaths);
            ArgumentNullException.ThrowIfNull(localDeletedPaths);
            ArgumentNullException.ThrowIfNull(localRenames);
            List<string> deletedPaths = NormalizePaths(localDeletedPaths);
            List<string> changedPaths = NormalizePaths(localChangedPaths.Concat(deletedPaths));
            return new SyncRunScope(true, changedPaths, deletedPaths, localRenames.Distinct().ToArray());
        }

        internal bool HasObservedLocalChange(string relativePath)
        {
            string path = SyncPath.Normalize(relativePath);
            while (true)
            {
                if (_localChangedPathKeys.Contains(path))
                {
                    return true;
                }
                int separator = path.LastIndexOf('/');
                if (separator < 0)
                {
                    return false;
                }
                path = path[..separator];
            }
        }

        /// <summary>
        /// Creates a scope for local changed paths.
        /// </summary>
        public static SyncRunScope ForLocalChangedPaths(IEnumerable<string> relativePaths)
        {
            return ForLocalChangedPaths(relativePaths, Array.Empty<string>());
        }

        /// <summary>
        /// Creates a scope for local changed paths.
        /// </summary>
        public static SyncRunScope ForLocalChangedPaths(
            IEnumerable<string> relativePaths,
            IEnumerable<string> localDeletedPaths,
            IEnumerable<LocalPathRename>? localRenames = null)
        {
            ArgumentNullException.ThrowIfNull(relativePaths);
            ArgumentNullException.ThrowIfNull(localDeletedPaths);
            List<string> deletedPaths = NormalizePaths(localDeletedPaths);
            List<string> paths = NormalizePaths(relativePaths.Concat(deletedPaths));
            if (paths.Count == 0)
            {
                throw new ArgumentException("At least one changed path is required for a scoped sync run.", nameof(relativePaths));
            }

            return new SyncRunScope(false, paths, deletedPaths, localRenames?.Distinct().ToArray() ?? []);
        }

        /// <summary>
        /// Adds the changes made inside a folder under its earlier names at the place where the folder is now.
        /// </summary>
        internal SyncRunScope FollowFolder(IReadOnlyCollection<string> earlierPaths, string currentPath)
        {
            List<string> Follow(IEnumerable<string> paths)
            {
                return paths.SelectMany(path => earlierPaths
                    .Where(earlier => IsInside(path, earlier))
                    .Select(earlier => SyncPathOperations.ReplacePathPrefix(path, earlier, currentPath))).ToList();
            }

            List<string> changed = Follow(LocalChangedPaths);
            if (changed.Count == 0)
            {
                return this;
            }

            IEnumerable<LocalPathRename> renames = LocalRenames.SelectMany(rename => earlierPaths
                .Where(earlier => IsInside(rename.SourcePath, earlier) && IsInside(rename.TargetPath, earlier))
                .Select(earlier => new LocalPathRename(
                    SyncPathOperations.ReplacePathPrefix(rename.SourcePath, earlier, currentPath),
                    SyncPathOperations.ReplacePathPrefix(rename.TargetPath, earlier, currentPath))));
            return new SyncRunScope(
                IsFull,
                NormalizePaths(LocalChangedPaths.Concat(changed)),
                NormalizePaths(LocalDeletedPaths.Concat(Follow(LocalDeletedPaths))),
                [.. LocalRenames, .. renames]);
        }

        private static bool IsInside(string path, string folderPath)
        {
            return path.Length > folderPath.Length
                && path[folderPath.Length] == '/'
                && path.StartsWith(folderPath, StringComparison.OrdinalIgnoreCase);
        }

        private static List<string> NormalizePaths(IEnumerable<string> relativePaths)
        {
            return relativePaths
                .Select(SyncPath.Normalize)
                .Where(static path => !string.IsNullOrWhiteSpace(path) && !SyncPathIgnoreRules.ShouldIgnore(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
