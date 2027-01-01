// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsPinnedFileListing
    {
        private static readonly EnumerationOptions DirectFiles = new()
        {
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
        };

        private readonly Dictionary<string, HashSet<string>?> _pinnedNamesByDirectory = new(StringComparer.OrdinalIgnoreCase);

        public bool MayBePinned(string fullPath)
        {
            string directoryPath = Path.GetDirectoryName(fullPath)
                ?? throw new ArgumentException("A file path with a parent directory is required.", nameof(fullPath));
            if (!_pinnedNamesByDirectory.TryGetValue(directoryPath, out HashSet<string>? pinnedNames))
            {
                pinnedNames = ListPinnedNames(directoryPath);
                _pinnedNamesByDirectory.Add(directoryPath, pinnedNames);
            }

            return pinnedNames is null || pinnedNames.Contains(Path.GetFileName(fullPath));
        }

        private static HashSet<string>? ListPinnedNames(string directoryPath)
        {
            try
            {
                return new DirectoryInfo(directoryPath)
                    .EnumerateFiles("*", DirectFiles)
                    .Where(static file => WindowsCloudFilesPinStateResolver.HasPinnedAttribute(file.Attributes))
                    .Select(static file => file.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceInformation(
                    "Files of {0} are checked one by one because the folder could not be listed: {1}",
                    directoryPath,
                    exception.Message);
                return null;
            }
        }
    }
}
