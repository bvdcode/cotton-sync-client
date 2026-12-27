using Cotton.Nodes;
using Cotton.Files;
using Cotton.Sync.Remote;

namespace Cotton.Sync.Tests
{
    public class RemoteDirectoryMovePlannerTests
    {
        [Test]
        public void BuildUniqueRemoteFilesById_DropsAmbiguousIdsAndKeepsUniqueFiles()
        {
            Guid duplicateId = Guid.NewGuid();
            Guid uniqueId = Guid.NewGuid();
            RemoteFileSnapshot first = RemoteFile("A/a.txt", duplicateId);
            RemoteFileSnapshot duplicate = RemoteFile("B/a.txt", duplicateId);
            RemoteFileSnapshot unique = RemoteFile("C/c.txt", uniqueId);

            Dictionary<Guid, RemoteFileSnapshot> result = RemoteDirectoryMovePlanner.BuildUniqueRemoteFilesById(
                [first, duplicate, unique]);

            Assert.Multiple(() =>
            {
                Assert.That(result.ContainsKey(duplicateId), Is.False);
                Assert.That(result[uniqueId].RelativePath, Is.EqualTo(unique.RelativePath));
            });
        }

        [Test]
        public void BuildUniqueRemoteDirectoriesById_DropsAmbiguousIdsAndKeepsUniqueDirectories()
        {
            Guid duplicateId = Guid.NewGuid();
            Guid uniqueId = Guid.NewGuid();
            RemoteDirectorySnapshot first = RemoteDirectory("A", duplicateId);
            RemoteDirectorySnapshot duplicate = RemoteDirectory("B", duplicateId);
            RemoteDirectorySnapshot unique = RemoteDirectory("C", uniqueId);

            Dictionary<Guid, RemoteDirectorySnapshot> result = RemoteDirectoryMovePlanner.BuildUniqueRemoteDirectoriesById(
                [first, duplicate, unique]);

            Assert.Multiple(() =>
            {
                Assert.That(result.ContainsKey(duplicateId), Is.False);
                Assert.That(result[uniqueId].RelativePath, Is.EqualTo(unique.RelativePath));
            });
        }

        private static RemoteFileSnapshot RemoteFile(string relativePath, Guid id)
        {
            return new RemoteFileSnapshot
            {
                RelativePath = relativePath,
                File = new NodeFileManifestDto { Id = id },
            };
        }

        private static RemoteDirectorySnapshot RemoteDirectory(string relativePath, Guid id)
        {
            return new RemoteDirectorySnapshot
            {
                RelativePath = relativePath,
                Node = new NodeDto { Id = id, Name = Path.GetFileName(relativePath) },
            };
        }
    }
}
