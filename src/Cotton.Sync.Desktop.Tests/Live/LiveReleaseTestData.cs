// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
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
        private static readonly Dictionary<string, (int Linux, int Windows)> SeedSizes = BuildSeedSizes();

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
                || SeedSizes.Keys.Any(key => key.StartsWith(parts[1] + "/", StringComparison.Ordinal)));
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
                return file.SizeBytes is > 0 and <= MaxMutationBytes
                    && file.Name is "local-upload.txt" or "local-renamed.txt" or "remote-origin.txt" or "remote-renamed.txt"
                        or "local-upload.txt.rename-stage" or "remote-origin.txt.rename-stage";
            }
            return SeedSizes.TryGetValue(parts[1] + "/" + file.Name, out (int Linux, int Windows) sizes)
                && (file.SizeBytes == sizes.Linux || file.SizeBytes == sizes.Windows);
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

        private static Dictionary<string, (int Linux, int Windows)> BuildSeedSizes()
        {
            Dictionary<string, (int, int)> sizes = new(StringComparer.Ordinal);
            foreach (LiveSyncSmokeSeedFile file in LiveSyncSmokeSeedPlan.Build(MaxSeedCount, DateTime.UnixEpoch))
            {
                int bytes = Encoding.UTF8.Preamble.Length + Encoding.UTF8.GetByteCount(file.Content);
                int linuxBytes = bytes - file.Content.Count('\r');
                sizes.Add(file.RelativePath, (linuxBytes, linuxBytes + file.Content.Count('\n')));
            }
            return sizes;
        }
    }
}
