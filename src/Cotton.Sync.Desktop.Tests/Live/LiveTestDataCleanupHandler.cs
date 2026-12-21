// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cotton.Files;
using Cotton.Nodes;

namespace Cotton.Sync.Desktop.Tests.Live
{
    internal class LiveTestDataCleanupHandler : HttpMessageHandler
    {
        public int UnauthorizedTrashReads { get; set; }
        public int RefreshCount { get; private set; }
        public Guid RootId { get; } = Guid.NewGuid();
        public Guid TrashId { get; } = Guid.NewGuid();
        public Guid WrapperId { get; } = Guid.NewGuid();
        public Guid FirstNamespaceId { get; } = Guid.NewGuid();
        public Guid SecondNamespaceId { get; } = Guid.NewGuid();
        public Guid FirstFileId { get; } = Guid.NewGuid();
        public Guid SecondFileId { get; } = Guid.NewGuid();
        public List<NodeDto> ExtraRoots { get; } = [];
        public List<NodeFileManifestDto> ExtraTrash { get; } = [];
        public Dictionary<Guid, NodeContentDto> Children { get; } = [];
        public Guid? IncompleteListing { get; set; }
        public bool IsPublic { get; set; } = true;
        public List<string> Deletes { get; } = [];
        public List<string> Reads { get; } = [];
        public Queue<HttpRequestException> ReadFailures { get; } = [];
        public string? FailingPathFragment { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/auth/refresh", StringComparison.Ordinal))
            {
                RefreshCount++;
                return Task.FromResult(JsonResponse(new { accessToken = "refreshed-access", refreshToken = "refreshed-refresh" }));
            }
            if (request.Method == HttpMethod.Delete)
            {
                Deletes.Add(request.RequestUri.PathAndQuery);
                return Task.FromResult(JsonResponse(Guid.NewGuid()));
            }
            Reads.Add(request.RequestUri.PathAndQuery);
            if (UnauthorizedTrashReads > 0 && request.RequestUri.Query.Contains("nodeType=trash&", StringComparison.Ordinal))
            {
                UnauthorizedTrashReads--;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
            if ((FailingPathFragment is null || path.Contains(FailingPathFragment, StringComparison.Ordinal))
                && ReadFailures.TryDequeue(out HttpRequestException? failure))
            {
                return Task.FromException<HttpResponseMessage>(failure);
            }
            if (path.EndsWith("/server/info", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(new { isPublicInstance = IsPublic }));
            }
            if (path.EndsWith("/users/me/storage-quota", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(new { usedBytes = 900L, quotaBytes = 1000L, availableBytes = 100L }));
            }
            if (path.EndsWith("/resolver", StringComparison.Ordinal))
            {
                Guid id = request.RequestUri.Query.Contains("trash", StringComparison.Ordinal) ? TrashId : RootId;
                return Task.FromResult(JsonResponse(new NodeDto { Id = id, Name = "Root" }));
            }
            return Task.FromResult(ChildrenResponse(request.RequestUri));
        }

        private HttpResponseMessage ChildrenResponse(Uri uri)
        {
            Guid listingId = Guid.Parse(uri.Segments[^2].TrimEnd('/'));
            bool firstPage = uri.Query.Contains("page=1&", StringComparison.Ordinal);
            NodeContentDto content = new();
            int total;
            if (listingId == RootId)
            {
                content.Nodes = firstPage
                    ? [Namespace(FirstNamespaceId)]
                    : [Namespace(SecondNamespaceId), new NodeDto { Id = Guid.NewGuid(), Name = "Documents" },
                        new NodeDto { Id = Guid.NewGuid(), Name = LiveTestDataCleanup.NamespacePrefix + "notes" }, .. ExtraRoots];
                total = 4 + ExtraRoots.Count;
            }
            else if (listingId == TrashId)
            {
                content.Nodes = [new NodeDto { Id = WrapperId, Name = "Trash item" }];
                total = 1;
            }
            else if (listingId == WrapperId)
            {
                content.Files =
                [
                    new NodeFileManifestDto { Id = FirstFileId, Metadata = Parents(FirstNamespaceId, Namespace(FirstNamespaceId).Name) },
                    new NodeFileManifestDto { Id = SecondFileId, Metadata = Parents(SecondNamespaceId, Namespace(SecondNamespaceId).Name) },
                    new NodeFileManifestDto { Id = Guid.NewGuid(), Metadata = Parents(Guid.NewGuid(), "Documents") },
                    new NodeFileManifestDto { Id = Guid.NewGuid(), Name = LiveTestDataCleanup.NamespacePrefix + FirstNamespaceId.ToString("N") },
                    .. ExtraTrash,
                ];
                total = content.Files.Count;
            }
            else if (Children.TryGetValue(listingId, out NodeContentDto? listing))
            {
                content = listing;
                total = content.Nodes.Count + content.Files.Count;
                if (IncompleteListing == listingId)
                {
                    total++;
                    if (!firstPage)
                    {
                        content = new();
                    }
                }
            }
            else
            {
                throw new InvalidOperationException("Unexpected test request: " + uri.AbsolutePath);
            }
            HttpResponseMessage response = JsonResponse(content);
            response.Headers.Add("X-Total-Count", total.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return response;
        }

        public NodeDto AddFolder(Guid parentId, string name)
        {
            NodeDto node = new() { Id = Guid.NewGuid(), Name = name, ParentId = parentId };
            Children.Add(node.Id, new NodeContentDto { Id = node.Id, Node = node });
            List<NodeDto> siblings = parentId == RootId ? ExtraRoots : Children[parentId].Nodes;
            siblings.Add(node);
            return node;
        }

        private static NodeDto Namespace(Guid id)
        {
            return new NodeDto { Id = id, Name = LiveTestDataCleanup.NamespacePrefix + id.ToString("N") };
        }

        private static Dictionary<string, string> Parents(Guid id, string name)
        {
            return new() { ["originalParentsV1"] = JsonSerializer.Serialize(new[] { new { id, name } }) };
        }

        private static HttpResponseMessage JsonResponse<T>(T value)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
        }
    }
}
