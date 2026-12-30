// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cotton.Auth;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sdk.Auth;

namespace Cotton.Sync.Desktop.Tests.Live
{
    internal class LiveTestDataCleanup(
        ICottonCloudClient client, HttpClient http, ICottonTokenStore tokens, Uri server)
    {
        public const string NamespacePrefix = "SyncLoadAcceptance-";
        private const int PageSize = 100;
        private const int ReadAttempts = 3;
        private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromSeconds(1);
        private const string OriginalParentsKey = "originalParentsV1";

        public async Task ClearAbandonedAsync(CancellationToken cancellationToken)
        {
            using JsonDocument info = await GetAsync<JsonDocument>("api/v1/server/info", cancellationToken);
            if (!info.RootElement.GetProperty("isPublicInstance").GetBoolean())
            {
                throw new InvalidOperationException("Abandoned-test cleanup requires a public QA instance.");
            }
            long before = await ReadUsedBytesAsync(cancellationToken);
            await ClearCoreAsync(null, cancellationToken);
            long after = await ReadUsedBytesAsync(cancellationToken);
            await TestContext.Progress.WriteLineAsync($"Abandoned test cleanup: before={before}, after={after}, reclaimed={before - after} bytes.");
        }

        public Task ClearAsync(Guid namespaceId, CancellationToken cancellationToken)
        {
            return ClearCoreAsync(namespaceId, cancellationToken);
        }

        private async Task ClearCoreAsync(Guid? namespaceId, CancellationToken cancellationToken)
        {
            NodeDto activeRoot = await client.Nodes.ResolveAsync(cancellationToken: cancellationToken);
            List<NodeDto> folders = [];
            List<NodeFileManifestDto> files = [];
            await foreach (NodeContentDto page in ReadPagesAsync(activeRoot.Id, trash: false, cancellationToken))
            {
                folders.AddRange(page.Nodes.Where(node => IsNamespace(node.Name)
                    && (!namespaceId.HasValue || node.Id == namespaceId.Value)));
                if (namespaceId is null)
                {
                    await CollectReleasesAsync(activeRoot.Id, page.Nodes, folders, cancellationToken);
                }
            }
            await CollectTrashAsync(namespaceId, folders, files, cancellationToken, activeRoot.Id);

            await DeleteCollectedAsync(folders, files, cancellationToken);
        }

        private async Task CollectReleasesAsync(Guid rootId, List<NodeDto> nodes, List<NodeDto> folders,
            CancellationToken cancellationToken)
        {
            foreach (NodeDto node in nodes.Where(node => node.ParentId == rootId && LiveReleaseTestData.IsNamespace(node.Name)))
            {
                if (await IsReleaseTreeAsync(node, cancellationToken))
                {
                    folders.Add(node);
                }
                else
                {
                    await TestContext.Progress.WriteLineAsync("Preserved a release namespace with an unrecognized layout.");
                }
            }
        }

        private async Task<bool> IsReleaseTreeAsync(NodeDto root, CancellationToken cancellationToken)
        {
            Queue<(NodeDto Node, string Path)> pending = new([(root, string.Empty)]);
            HashSet<string> paths = new(StringComparer.Ordinal);
            while (pending.TryDequeue(out (NodeDto Node, string Path) item))
            {
                await foreach (NodeContentDto page in ReadPagesAsync(item.Node.Id, trash: false, cancellationToken))
                {
                    if (!LiveReleaseTestData.MatchesPage(page, item.Node, item.Path))
                    {
                        return false;
                    }
                    foreach (NodeDto child in page.Nodes)
                    {
                        string path = item.Path.Length == 0 ? child.Name : item.Path + "/" + child.Name;
                        if (child.ParentId != item.Node.Id || child.Name.Contains('/')
                            || !paths.Add(path) || !LiveReleaseTestData.IsDirectory(path))
                        {
                            return false;
                        }
                        pending.Enqueue((child, path));
                    }
                }
            }
            return paths.Count > 0;
        }

        public async Task ClearTrashAsync(Guid namespaceId, CancellationToken cancellationToken)
        {
            List<NodeDto> folders = [];
            List<NodeFileManifestDto> files = [];
            await CollectTrashAsync(namespaceId, folders, files, cancellationToken);
            await DeleteCollectedAsync(folders, files, cancellationToken);
        }

        private async Task DeleteCollectedAsync(List<NodeDto> folders, List<NodeFileManifestDto> files,
            CancellationToken cancellationToken)
        {
            foreach (NodeFileManifestDto file in files.DistinctBy(file => file.Id))
            {
                await client.Files.DeleteAsync(file.Id, skipTrash: true, cancellationToken: cancellationToken);
            }
            foreach (NodeDto folder in folders.DistinctBy(folder => folder.Id))
            {
                await client.Nodes.DeleteAsync(folder.Id, skipTrash: true, cancellationToken);
            }
            await TestContext.Progress.WriteLineAsync($"Test data cleanup: {folders.Count} namespaces/folders and {files.Count} trashed files.");
        }

        private async Task CollectTrashAsync(Guid? namespaceId, List<NodeDto> folders,
            List<NodeFileManifestDto> files, CancellationToken cancellationToken, Guid? activeRootId = null)
        {
            NodeDto trashRoot = await GetAsync<NodeDto>("api/v1/layouts/resolver?nodeType=trash", cancellationToken);
            Queue<Guid> pending = new([trashRoot.Id]);
            HashSet<Guid> visited = [];
            while (pending.TryDequeue(out Guid nodeId))
            {
                if (!visited.Add(nodeId))
                {
                    throw new InvalidDataException("Repeated node in test-account trash listing.");
                }
                await foreach (NodeContentDto page in ReadPagesAsync(nodeId, trash: true, cancellationToken))
                {
                    files.AddRange(page.Files.Where(file => BelongsToNamespace(file.Metadata, namespaceId, activeRootId, file)));
                    foreach (NodeDto child in page.Nodes)
                    {
                        if ((IsNamespace(child.Name) && (!namespaceId.HasValue || child.Id == namespaceId.Value))
                            || BelongsToNamespace(child.Metadata, namespaceId))
                        {
                            folders.Add(child);
                        }
                        else
                        {
                            pending.Enqueue(child.Id);
                        }
                    }
                }
            }
        }

        public async Task<long> RequireAvailableBytesAsync(long requiredBytes, CancellationToken cancellationToken)
        {
            using JsonDocument quota = await GetAsync<JsonDocument>("api/v1/users/me/storage-quota", cancellationToken);
            long used = quota.RootElement.GetProperty("usedBytes").GetInt64();
            JsonElement available = quota.RootElement.GetProperty("availableBytes");
            await TestContext.Progress.WriteLineAsync($"Test-account storage: used={used}, available={available}, required={requiredBytes} bytes.");
            if (available.ValueKind != JsonValueKind.Null && available.GetInt64() < requiredBytes)
            {
                throw new InvalidOperationException("The test account does not have enough quota for this scenario.");
            }
            return used;
        }

        public async Task<long> ReadUsedBytesAsync(CancellationToken cancellationToken)
        {
            using JsonDocument quota = await GetAsync<JsonDocument>("api/v1/users/me/storage-quota", cancellationToken);
            return quota.RootElement.GetProperty("usedBytes").GetInt64();
        }

        internal static bool IsNamespace(string name)
        {
            return name.Length == NamespacePrefix.Length + 32
                && name.StartsWith(NamespacePrefix, StringComparison.Ordinal)
                && Guid.TryParseExact(name[NamespacePrefix.Length..], "N", out _);
        }

        private static bool BelongsToNamespace(IReadOnlyDictionary<string, string> metadata, Guid? namespaceId,
            Guid? activeRootId = null, NodeFileManifestDto? file = null)
        {
            if (!metadata.TryGetValue(OriginalParentsKey, out string? savedParents))
            {
                return false;
            }
            using JsonDocument parents = JsonDocument.Parse(savedParents);
            foreach (JsonElement parent in parents.RootElement.EnumerateArray())
            {
                Guid id = parent.GetProperty("id").GetGuid();
                string name = parent.GetProperty("name").GetString() ?? string.Empty;
                if (IsNamespace(name) && (!namespaceId.HasValue || id == namespaceId.Value))
                {
                    return true;
                }
            }
            return namespaceId is null && activeRootId is Guid root && file is not null
                && LiveReleaseTestData.IsTrashedFile(parents.RootElement, root, file);
        }

        private async IAsyncEnumerable<NodeContentDto> ReadPagesAsync(
            Guid nodeId, bool trash,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            HashSet<Guid> seen = [];
            int? expectedTotal = null;
            for (int page = 1; ; page++)
            {
                string kind = trash ? "trash" : "default";
                string path = $"api/v1/layouts/nodes/{nodeId}/children?nodeType={kind}&page={page}&pageSize={PageSize}&depth=0";
                using HttpResponseMessage response = await SendReadAsync(path, cancellationToken);
                response.EnsureSuccessStatusCode();
                NodeContentDto content = await response.Content.ReadFromJsonAsync<NodeContentDto>(cancellationToken)
                    ?? throw new InvalidDataException("Empty test-account directory listing.");
                int total = int.Parse(response.Headers.GetValues("X-Total-Count").Single(), CultureInfo.InvariantCulture);
                expectedTotal ??= total;
                int previous = seen.Count;
                seen.UnionWith(content.Nodes.Select(node => node.Id));
                seen.UnionWith(content.Files.Select(file => file.Id));
                if (expectedTotal != total || seen.Count > total || seen.Count - previous != content.Nodes.Count + content.Files.Count
                    || (seen.Count == previous && seen.Count != total))
                {
                    throw new InvalidDataException("Test-account directory listing changed during cleanup.");
                }
                yield return content;
                if (seen.Count == total)
                {
                    yield break;
                }
            }
        }

        private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await SendReadAsync(path, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new InvalidDataException("Empty test-account response.");
        }

        private async Task<HttpRequestMessage> CreateRequestAsync(string path, CancellationToken cancellationToken)
        {
            TokenPairDto session = await tokens.GetAsync(cancellationToken)
                ?? throw new InvalidOperationException("Test-account session is unavailable.");
            HttpRequestMessage request = new(HttpMethod.Get, new Uri(server, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            return request;
        }

        private async Task<HttpResponseMessage> SendReadAsync(string path, CancellationToken cancellationToken)
        {
            bool refreshed = false;
            for (int attempt = 1; ; attempt++)
            {
                using HttpRequestMessage request = await CreateRequestAsync(path, cancellationToken);
                HttpResponseMessage response;
                try
                {
                    response = await http.SendAsync(request, cancellationToken);
                }
                catch (HttpRequestException exception) when (exception.StatusCode is null
                    && attempt < ReadAttempts && !cancellationToken.IsCancellationRequested)
                {
                    await TestContext.Progress.WriteLineAsync($"Test-account GET {path} lost its connection; "
                        + $"retrying attempt {attempt + 1} of {ReadAttempts}: {exception.Message}");
                    await Task.Delay(ReadRetryDelay, cancellationToken);
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.Unauthorized || refreshed)
                {
                    return response;
                }

                response.Dispose();
                await client.Auth.RefreshAsync(cancellationToken: cancellationToken);
                refreshed = true;
            }
        }
    }
}
