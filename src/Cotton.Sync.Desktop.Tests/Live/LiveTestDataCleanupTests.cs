// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Text;
using System.Text.Json;
using Cotton.Auth;
using Cotton.Files;
using Cotton.Nodes;
using Cotton.Sdk;
using Cotton.Sdk.Auth;
using Cotton.Sync.Desktop.Startup;

namespace Cotton.Sync.Desktop.Tests.Live
{
    public class LiveTestDataCleanupTests
    {
        private const int LinuxSeedBytes = 8_388_678;
        private const int WindowsSeedBytes = 8_388_680;
        private LiveTestDataCleanupHandler _handler = null!;
        private HttpClient _http = null!;
        private CottonCloudClient _client = null!;
        private LiveTestDataCleanup _cleanup = null!;

        [SetUp]
        public async Task SetUp()
        {
            _handler = new LiveTestDataCleanupHandler();
            _http = new HttpClient(_handler);
            InMemoryCottonTokenStore tokens = new();
            await tokens.SaveAsync(new TokenPairDto { AccessToken = "test-access", RefreshToken = "test-refresh" });
            Uri server = new("https://sync-test.invalid");
            _client = new CottonCloudClient(_http, tokens, new CottonSdkOptions { BaseAddress = server });
            _cleanup = new LiveTestDataCleanup(_client, _http, tokens, server);
        }

        [TearDown]
        public async Task TearDown()
        {
            await _client.DisposeAsync();
            _http.Dispose();
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task ClearAsync_RemovesOnlyOwnedNamespacesAndTheirTrashAcrossPages(bool abandoned)
        {
            if (abandoned)
            {
                await _cleanup.ClearAbandonedAsync(CancellationToken.None);
            }
            else
            {
                await _cleanup.ClearAsync(_handler.FirstNamespaceId, CancellationToken.None);
            }

            List<string> expected =
            [
                $"/api/v1/files/{_handler.FirstFileId}?skipTrash=true",
                $"/api/v1/layouts/nodes/{_handler.FirstNamespaceId}?skipTrash=true",
            ];
            if (abandoned)
            {
                expected.Add($"/api/v1/files/{_handler.SecondFileId}?skipTrash=true");
                expected.Add($"/api/v1/layouts/nodes/{_handler.SecondNamespaceId}?skipTrash=true");
            }
            Assert.That(_handler.Deletes, Is.EquivalentTo(expected));
            Assert.That(_handler.Reads.Any(path => path.Contains("page=2&", StringComparison.Ordinal)), Is.True);
        }

        [TestCase(1)]
        [TestCase(2)]
        public async Task ClearTrashAsync_RefreshesTheSessionOnceBeforeDeleting(int unauthorizedReads)
        {
            _handler.UnauthorizedTrashReads = unauthorizedReads;
            if (unauthorizedReads == 1)
            {
                await _cleanup.ClearTrashAsync(_handler.FirstNamespaceId, CancellationToken.None);
                Assert.That(_handler.Deletes, Is.EqualTo(new[] { $"/api/v1/files/{_handler.FirstFileId}?skipTrash=true" }));
            }
            else
            {
                Assert.ThrowsAsync<HttpRequestException>(() => _cleanup.ClearTrashAsync(_handler.FirstNamespaceId, CancellationToken.None));
                Assert.That(_handler.Deletes, Is.Empty);
            }
            Assert.That(_handler.RefreshCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ClearAbandonedAsync_RecognizesGeneratedReleaseTreeAndNestedTrash()
        {
            NodeDto release = _handler.AddFolder(_handler.RootId, ReleaseName());
            NodeDto mode = _handler.AddFolder(release.Id, "full-mirror");
            foreach (LiveSyncSmokeSeedFile seed in LiveSyncSmokeSeedPlan.Build(16, DateTime.UtcNow))
            {
                NodeDto parent = mode;
                string[] segments = seed.RelativePath.Split('/');
                foreach (string name in segments[..^1])
                {
                    parent = _handler.Children[parent.Id].Nodes.SingleOrDefault(folder => folder.Name == name)
                        ?? _handler.AddFolder(parent.Id, name);
                }
                _handler.Children[parent.Id].Files.Add(new NodeFileManifestDto
                {
                    NodeId = parent.Id, Id = Guid.NewGuid(), Name = segments[^1],
                    SizeBytes = Encoding.UTF8.Preamble.Length + Encoding.UTF8.GetByteCount(seed.Content),
                });
            }
            Guid seedId = AddTrash(_handler.RootId, release.Name, mode.Name, "content.bin", LinuxSeedBytes, "pre-existing", "large");
            await _cleanup.ClearAbandonedAsync(CancellationToken.None);

            Assert.That(_handler.Deletes, Does.Contain($"/api/v1/layouts/nodes/{release.Id}?skipTrash=true"));
            Assert.That(_handler.Deletes, Does.Contain($"/api/v1/files/{seedId}?skipTrash=true"));
        }

        [Test]
        public async Task ClearAbandonedAsync_RemovesInterruptedReleaseAndProvenTrashOnly()
        {
            NodeDto release = _handler.AddFolder(_handler.RootId, ReleaseName());
            AddSeed(release, "full-mirror", LinuxSeedBytes);
            AddSeed(release, "windows-virtual-files", WindowsSeedBytes);
            Guid first = AddTrash(_handler.RootId, release.Name, "full-mirror", "local-renamed.txt");
            Guid second = AddTrash(_handler.RootId, ReleaseName(), "windows-virtual-files", "remote-renamed.txt");
            AddTrash(Guid.NewGuid(), release.Name, "full-mirror", "local-renamed.txt");
            AddTrash(_handler.RootId, release.Name, "backup", "local-renamed.txt");
            AddTrash(_handler.RootId, release.Name, "full-mirror", "private.txt");
            AddTrash(_handler.RootId, release.Name + "-copy", "full-mirror", "local-renamed.txt");

            await _cleanup.ClearAbandonedAsync(CancellationToken.None);

            Assert.That(_handler.Deletes, Has.Count.EqualTo(7));
            Assert.That(_handler.Deletes, Does.Contain($"/api/v1/layouts/nodes/{release.Id}?skipTrash=true"));
            Assert.That(_handler.Deletes, Does.Contain($"/api/v1/files/{first}?skipTrash=true"));
            Assert.That(_handler.Deletes, Does.Contain($"/api/v1/files/{second}?skipTrash=true"));
        }

        [Test]
        public async Task ClearAbandonedAsync_PreservesUnrecognizedAndMixedTrees()
        {
            NodeDto mixed = _handler.AddFolder(_handler.RootId, ReleaseName());
            NodeDto large = AddSeed(mixed, "full-mirror", LinuxSeedBytes);
            _handler.Children[large.Id].Files.Add(new NodeFileManifestDto
            {
                NodeId = large.Id, Id = Guid.NewGuid(), Name = "private.txt",
            });
            AddSeed(_handler.AddFolder(_handler.RootId, ReleaseName()), "backup", LinuxSeedBytes);
            AddSeed(_handler.AddFolder(_handler.RootId, ReleaseName()), "full-mirror", 1234);
            AddSeed(_handler.AddFolder(_handler.RootId, ReleaseName() + "-copy"), "full-mirror", LinuxSeedBytes);
            _handler.AddFolder(_handler.RootId, ReleaseName());

            await _cleanup.ClearAbandonedAsync(CancellationToken.None);

            Assert.That(_handler.Deletes, Has.Count.EqualTo(4));
        }

        [Test]
        public async Task ScopedCleanup_DoesNotInspectOrRemoveReleaseData()
        {
            NodeDto release = _handler.AddFolder(_handler.RootId, ReleaseName());
            AddSeed(release, "full-mirror", LinuxSeedBytes);
            AddTrash(_handler.RootId, release.Name, "full-mirror", "local-renamed.txt");

            await _cleanup.ClearAsync(_handler.FirstNamespaceId, CancellationToken.None);
            await _cleanup.ClearTrashAsync(_handler.SecondNamespaceId, CancellationToken.None);

            Assert.That(_handler.Deletes, Has.Count.EqualTo(3));
            Assert.That(_handler.Reads.Any(path => path.Contains(release.Id.ToString(), StringComparison.Ordinal)), Is.False);
        }

        [Test]
        public void ClearAbandonedAsync_StopsOnMalformedTrashMetadata()
        {
            _handler.ExtraTrash.Add(new NodeFileManifestDto
            {
                Id = Guid.NewGuid(), Metadata = new() { ["originalParentsV1"] = "[" },
            });
            Assert.CatchAsync<JsonException>(() => _cleanup.ClearAbandonedAsync(CancellationToken.None));
            Assert.That(_handler.Deletes, Is.Empty);
        }

        [Test]
        public void ClearAbandonedAsync_StopsOnRepeatedEntries()
        {
            NodeDto release = _handler.AddFolder(_handler.RootId, ReleaseName());
            NodeDto leaf = AddSeed(release, "full-mirror", LinuxSeedBytes);
            List<NodeFileManifestDto> files = _handler.Children[leaf.Id].Files;
            files.Add(files.Single());
            Assert.ThrowsAsync<InvalidDataException>(() => _cleanup.ClearAbandonedAsync(CancellationToken.None));
            Assert.That(_handler.Deletes, Is.Empty);
        }

        [Test]
        public void ClearAbandonedAsync_RequiresCompleteListingsBeforeDeletingAnything()
        {
            NodeDto release = _handler.AddFolder(_handler.RootId, ReleaseName());
            _handler.IncompleteListing = AddSeed(release, "full-mirror", LinuxSeedBytes).Id;

            Assert.ThrowsAsync<InvalidDataException>(() => _cleanup.ClearAbandonedAsync(CancellationToken.None));
            Assert.That(_handler.Deletes, Is.Empty);
        }

        private static string ReleaseName() => $"SyncReleaseAcceptance-{Guid.NewGuid():N}";

        private NodeDto AddSeed(NodeDto release, string mode, int bytes)
        {
            NodeDto modeFolder = _handler.AddFolder(release.Id, mode);
            NodeDto seed = _handler.AddFolder(modeFolder.Id, "pre-existing");
            NodeDto large = _handler.AddFolder(seed.Id, "large");
            _handler.Children[large.Id].Files.Add(new NodeFileManifestDto
            {
                NodeId = large.Id, Id = Guid.NewGuid(), Name = "content.bin", SizeBytes = bytes,
            });
            return large;
        }

        private Guid AddTrash(Guid rootId, string release, string mode, string fileName, int bytes = 60, params string[] directories)
        {
            string parents = JsonSerializer.Serialize(new[]
            {
                new { id = rootId, name = "Root" },
                new { id = Guid.NewGuid(), name = release },
                new { id = Guid.NewGuid(), name = mode },
            }.Concat(directories.Select(name => new { id = Guid.NewGuid(), name })));
            NodeFileManifestDto file = new()
            {
                Id = Guid.NewGuid(), NodeId = _handler.WrapperId, Name = fileName, SizeBytes = bytes,
                Metadata = new() { ["originalParentsV1"] = parents },
            };
            _handler.ExtraTrash.Add(file);
            return file.Id;
        }

        [Test]
        public async Task ClearTrashAsync_PreservesActiveNamespaceAndUnrelatedTrash()
        {
            await _cleanup.ClearTrashAsync(_handler.FirstNamespaceId, CancellationToken.None);

            Assert.That(_handler.Deletes, Is.EqualTo(new[]
            {
                $"/api/v1/files/{_handler.FirstFileId}?skipTrash=true",
            }));
            Assert.That(_handler.Reads.Any(path => path.Contains(_handler.RootId.ToString(), StringComparison.Ordinal)), Is.False);
        }

        [Test]
        public async Task ClearTrashAsync_RetriesInterruptedListingWithoutRepeatingDeletes()
        {
            _handler.FailingPathFragment = "/children";
            _handler.ReadFailures.Enqueue(new HttpRequestException("Connection reset by peer."));

            await _cleanup.ClearTrashAsync(_handler.FirstNamespaceId, CancellationToken.None);

            Assert.That(_handler.Deletes, Is.EqualTo(new[]
            {
                $"/api/v1/files/{_handler.FirstFileId}?skipTrash=true",
            }));
            Assert.That(_handler.Reads.Count(path => path.Contains(_handler.TrashId.ToString(), StringComparison.Ordinal)),
                Is.EqualTo(2));
        }

        [Test]
        public async Task ReadUsedBytesAsync_RetriesInterruptedConnection()
        {
            _handler.ReadFailures.Enqueue(new HttpRequestException("Connection reset by peer."));

            Assert.That(await _cleanup.ReadUsedBytesAsync(CancellationToken.None), Is.EqualTo(900));
            Assert.That(_handler.Reads, Has.Count.EqualTo(2));
        }

        [Test]
        public void ReadUsedBytesAsync_StopsAfterThreeConnectionFailures()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                _handler.ReadFailures.Enqueue(new HttpRequestException("Connection reset by peer."));
            }

            Assert.ThrowsAsync<HttpRequestException>(() => _cleanup.ReadUsedBytesAsync(CancellationToken.None));
            Assert.That(_handler.Reads, Has.Count.EqualTo(3));
        }

        [Test]
        public void ReadUsedBytesAsync_DoesNotRetryAuthorizationFailure()
        {
            _handler.ReadFailures.Enqueue(new HttpRequestException("Unauthorized.", null,
                System.Net.HttpStatusCode.Unauthorized));

            Assert.ThrowsAsync<HttpRequestException>(() => _cleanup.ReadUsedBytesAsync(CancellationToken.None));
            Assert.That(_handler.Reads, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ClearAbandonedAsync_RefusesPrivateServerWithoutDeletingAnything()
        {
            _handler.IsPublic = false;
            Assert.ThrowsAsync<InvalidOperationException>(() => _cleanup.ClearAbandonedAsync(CancellationToken.None));
            Assert.That(_handler.Deletes, Is.Empty);
        }

        [Test]
        public async Task RequireAvailableBytesAsync_FailsBeforeTransferWhenQuotaIsInsufficient()
        {
            await _cleanup.RequireAvailableBytesAsync(100, CancellationToken.None);
            Assert.ThrowsAsync<InvalidOperationException>(() => _cleanup.RequireAvailableBytesAsync(101, CancellationToken.None));
            Assert.That(_handler.Deletes, Is.Empty);
        }
    }
}
