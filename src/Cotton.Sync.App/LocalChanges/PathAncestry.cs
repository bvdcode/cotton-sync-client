// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.LocalChanges
{
    internal static class PathAncestry
    {
        public static bool HasAncestor(string pathKey, IReadOnlySet<string> directoryKeys)
        {
            int separatorIndex = pathKey.LastIndexOf('/');
            while (separatorIndex > 0)
            {
                string parentKey = pathKey[..separatorIndex];
                if (directoryKeys.Contains(parentKey))
                {
                    return true;
                }

                separatorIndex = parentKey.LastIndexOf('/');
            }

            return false;
        }
    }
}
