using Cotton.Sync.Desktop.Platform;
using System.Security.Cryptography;
using System.Text;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesNativeApiIntegrationTests
    {
        [Test]
        [Explicit("Registers a temporary Windows Cloud Files sync root.")]
        public async Task DehydratePlaceholderIfContentMatches_UsesProtectedCloudFileHandle()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-cloud-files-dehydrate-" + Guid.NewGuid().ToString("N"));
            Guid pairId = Guid.NewGuid();
            Guid remoteRootId = Guid.NewGuid();
            string fileName = "book.txt";
            string filePath = Path.Combine(root, fileName);
            byte[] content = Encoding.UTF8.GetBytes("content to dehydrate");
            string contentHash = Convert.ToHexStringLower(SHA256.HashData(content));
            byte[] identity = new WindowsCloudFilesPlaceholderIdentity(
                WindowsCloudFilesPlaceholderIdentity.CurrentSchema,
                WindowsCloudFilesAdapter.ProviderId,
                pairId,
                remoteRootId,
                fileName,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                null,
                content.LongLength,
                contentHash,
                null,
                DateTime.UtcNow).ToBytes();
            WindowsCloudFilesNativeApi nativeApi = new();
            WindowsStorageProviderSyncRootRegistrar registrar = new(GetShellHelperPath());
            Directory.CreateDirectory(root);
            registrar.Register(new WindowsStorageProviderSyncRootRegistration(
                pairId,
                root,
                "dehydrate-integration-test",
                Path.Combine(AppContext.BaseDirectory, "Cotton.Sync.Desktop.exe")));
            nativeApi.RegisterSyncRoot(new WindowsCloudFilesNativeSyncRootRegistration(
                root,
                WindowsCloudFilesAdapter.ProviderName,
                "dehydrate-integration-test",
                WindowsCloudFilesProviderMetadata.ProviderGuid,
                WindowsCloudFilesPlaceholderFactory.CreateSyncRootIdentity(pairId, remoteRootId)));

            try
            {
                using WindowsCloudFilesConnection connection = nativeApi.ConnectSyncRoot(
                    new WindowsCloudFilesConnectionRequest(root, new NoopWindowsCloudFilesCallbackHandler()));
                await File.WriteAllBytesAsync(filePath, content);
                nativeApi.ConvertToPlaceholder(filePath, identity, isDirectory: false, markInSync: true);
                nativeApi.SetPinState(filePath, WindowsCloudFilesPinState.Unpinned);

                bool dehydrated = await nativeApi.DehydratePlaceholderIfContentMatchesAsync(
                    filePath,
                    contentHash,
                    contentValidated: null);

                Assert.Multiple(() =>
                {
                    Assert.That(dehydrated, Is.True);
                    Assert.That(nativeApi.GetPlaceholderState(filePath).HasFlag(WindowsCloudFilesPlaceholderState.Placeholder), Is.True);
                    Assert.That(File.GetAttributes(filePath).HasFlag(FileAttributes.Offline), Is.True);
                });
            }
            finally
            {
                nativeApi.UnregisterSyncRoot(root);
                registrar.Unregister(pairId, root);
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
