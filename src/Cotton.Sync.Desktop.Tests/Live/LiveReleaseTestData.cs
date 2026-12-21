// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text.Json;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sync.Desktop.Startup;

namespace Cotton.Sync.Desktop.Tests.Live
{
    internal static class LiveReleaseTestData
    {
        private const string Prefix = "SyncReleaseAcceptance-";
        private const int MaxSeedCount = 100;
        private const int MaxMutationBytes = 1024;
        private static readonly HashSet<string> SeedPaths = BuildSeedPaths();

        public static bool IsNamespace(string name)
        {
            return name.StartsWith(Prefix, StringComparison.Ordinal)
                && Guid.TryParseExact(name[Prefix.Length..], "N", out Guid id)
                && id.Version == 4 && name == Prefix + id.ToString("N");
        }

        public static bool MatchesPage(NodeContentDto page, NodeDto folder, string directory)
        {
            return page.Node.Id == folder.Id && page.Node.ParentId == folder.ParentId && page.Node.Name == folder.Name
                && page.Files.All(file => file.NodeId == folder.Id && IsFile(directory, file));
        }

        public static bool IsDirectory(string path)
        {
            string[] parts = path.Split('/', 2);
            return IsMode(parts[0]) && (parts.Length == 1
                || SeedPaths.Any(key => key.StartsWith(parts[1] + "/", StringComparison.Ordinal)));
        }

        private static bool IsFile(string directory, NodeFileManifestDto file)
        {
            string[] parts = directory.Split('/', 2);
            if (!IsMode(parts[0]) || file.Name.Contains('/'))
            {
                return false;
            }
            if (parts.Length == 1)
            {
                return IsMutationFile(file);
            }
            return IsSeedFile(parts[1] + "/" + file.Name, file.SizeBytes);
        }

        private static bool IsMutationFile(NodeFileManifestDto file)
        {
            return file.SizeBytes is > 0 and <= MaxMutationBytes
                && file.Name is "local-upload.txt" or "local-renamed.txt" or "remote-origin.txt" or "remote-renamed.txt"
                    or "local-upload.txt.rename-stage" or "remote-origin.txt.rename-stage";
        }

        private static bool IsSeedFile(string path, long sizeBytes)
        {
            if (!SeedPaths.Contains(path))
            {
                return false;
            }
            return path == "pre-existing/large/content.bin"
                ? sizeBytes is >= 8 * 1024 * 1024 and <= 9 * 1024 * 1024
                : sizeBytes is >= 0 and <= 1024;
        }

        public static bool IsTrashedFile(JsonElement parents, Guid rootId, NodeFileManifestDto file)
        {
            if (parents.GetArrayLength() < 3 || parents[0].GetProperty("id").GetGuid() != rootId
                || !IsNamespace(parents[1].GetProperty("name").GetString() ?? string.Empty))
            {
                return false;
            }
            string[] path = parents.EnumerateArray().Skip(2)
                .Select(parent => parent.GetProperty("name").GetString() ?? string.Empty).ToArray();
            return path.All(segment => segment.Length > 0 && !segment.Contains('/'))
                && IsFile(string.Join('/', path), file);
        }

        private static bool IsMode(string name) => name is "full-mirror" or "windows-virtual-files";

        private static HashSet<string> BuildSeedPaths()
        {
            HashSet<string> paths = new(StringComparer.Ordinal);
            foreach (LiveSyncSmokeSeedFile file in LiveSyncSmokeSeedPlan.Build(MaxSeedCount, DateTime.UnixEpoch))
            {
                paths.Add(file.RelativePath);
            }
            return paths;
        }
    }
}
