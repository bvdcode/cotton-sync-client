using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesAdapterTests
    {
        [Test]
        public void CreateFilePlaceholder_RollsBackStorageProviderWhenNativeRegistrationFails()
        {
            List<string> operations = new List<string>();
            FakeCloudFilesNativeApi nativeApi = new FakeCloudFilesNativeApi
            {
                OperationLog = operations,
                RegisterException = new WindowsCloudFilesNativeException("CfRegisterSyncRoot", unchecked((int)0x8007017C)),
            };
            FakeStorageProviderSyncRootRegistrar storageProvider = new FakeStorageProviderSyncRootRegistrar(operations);
            WindowsCloudFilesAdapter adapter = new WindowsCloudFilesAdapter(
                CreatePolicy(),
                nativeApi,
                storageProviderRegistrar: storageProvider);
            string root = Path.Combine(_tempDirectory, "root");

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                adapter.CreateFilePlaceholder(CreateRequest(root, "remote-only.txt")));

            Assert.Multiple(() =>
            {
                Assert.That(
                    operations,
                    Is.EqualTo(new[] { "storage-provider-register", "native-register", "storage-provider-unregister" }));
                Assert.That(storageProvider.Registrations, Is.Empty);
                Assert.That(storageProvider.UnregisteredSyncPairIds, Is.EqualTo(new[]
                {
                    Guid.Parse("11111111-1111-1111-1111-111111111111"),
                }));
                Assert.That(storageProvider.UnregisteredLocalRootPaths, Is.EqualTo(new[] { Path.GetFullPath(root) }));
            });
        }

        [Test]
        public void CreateFilePlaceholder_PreservesExistingStorageProviderRegistrationWhenNativeRegistrationFails()
        {
            List<string> operations = new List<string>();
            FakeCloudFilesNativeApi nativeApi = new FakeCloudFilesNativeApi
            {
                OperationLog = operations,
                RegisterException = new WindowsCloudFilesNativeException("CfRegisterSyncRoot", unchecked((int)0x8007017C)),
            };
            FakeStorageProviderSyncRootRegistrar storageProvider = new FakeStorageProviderSyncRootRegistrar(operations);
            storageProvider.Registrations.Add(new WindowsStorageProviderSyncRootRegistration(
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Path.GetFullPath(Path.Combine(_tempDirectory, "root")),
                WindowsCloudFilesProviderMetadata.ResolveVersion(),
                WindowsStorageProviderSyncRootRegistrar.ResolveDefaultIconResource()));
            WindowsCloudFilesAdapter adapter = new WindowsCloudFilesAdapter(
                CreatePolicy(),
                nativeApi,
                storageProviderRegistrar: storageProvider);

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                adapter.CreateFilePlaceholder(CreateRequest(Path.Combine(_tempDirectory, "root"), "remote-only.txt")));

            Assert.Multiple(() =>
            {
                Assert.That(
                    operations,
                    Is.EqualTo(new[] { "storage-provider-register", "native-register" }));
                Assert.That(storageProvider.UnregisteredSyncPairIds, Is.Empty);
                Assert.That(storageProvider.Registrations, Is.Not.Empty);
            });
        }

        [Test]
        public void ConnectSyncRoot_RollsBackNewRegistrationWhenConnectionFails()
        {
            List<string> operations = new List<string>();
            FakeCloudFilesNativeApi nativeApi = new FakeCloudFilesNativeApi
            {
                OperationLog = operations,
                ConnectException = new WindowsCloudFilesNativeException(
                    "CfConnectSyncRoot",
                    unchecked((int)0x8007017C)),
            };
            FakeStorageProviderSyncRootRegistrar storageProvider = new FakeStorageProviderSyncRootRegistrar(operations);
            WindowsCloudFilesAdapter adapter = new WindowsCloudFilesAdapter(
                CreatePolicy(),
                nativeApi,
                storageProviderRegistrar: storageProvider);
            SyncPairSettings syncPair = CreateSyncPair(Path.Combine(_tempDirectory, "root"));

            WindowsCloudFilesNativeException? exception = Assert.Throws<WindowsCloudFilesNativeException>(
                () => adapter.ConnectSyncRoot(syncPair, new RecordingCallbackHandler()));

            Assert.Multiple(() =>
            {
                Assert.That(exception?.Operation, Is.EqualTo("CfConnectSyncRoot"));
                Assert.That(
                    operations,
                    Is.EqualTo(new[]
                    {
                        "storage-provider-register",
                        "native-register",
                        "native-unregister",
                        "storage-provider-unregister",
                    }));
                Assert.That(nativeApi.Registrations, Has.Count.EqualTo(1));
                Assert.That(nativeApi.UnregisteredRoots, Is.EqualTo(new[] { Path.GetFullPath(syncPair.LocalRootPath) }));
                Assert.That(storageProvider.Registrations, Is.Empty);
            });

            nativeApi.ConnectException = null;
            using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(
                syncPair,
                new RecordingCallbackHandler());
            Assert.That(nativeApi.Registrations, Has.Count.EqualTo(2));
        }

        [Test]
        public void ConnectSyncRoot_KeepsExistingRegistrationWhenConnectionFails()
        {
            List<string> operations = new List<string>();
            FakeCloudFilesNativeApi nativeApi = new FakeCloudFilesNativeApi
            {
                OperationLog = operations,
                ConnectException = new WindowsCloudFilesNativeException(
                    "CfConnectSyncRoot",
                    unchecked((int)0x8007017C)),
            };
            FakeStorageProviderSyncRootRegistrar storageProvider = new FakeStorageProviderSyncRootRegistrar(operations);
            string root = Path.Combine(_tempDirectory, "root");
            storageProvider.Registrations.Add(new WindowsStorageProviderSyncRootRegistration(
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                Path.GetFullPath(root),
                WindowsCloudFilesProviderMetadata.ResolveVersion(),
                WindowsStorageProviderSyncRootRegistrar.ResolveDefaultIconResource()));
            WindowsCloudFilesAdapter adapter = new WindowsCloudFilesAdapter(
                CreatePolicy(),
                nativeApi,
                storageProviderRegistrar: storageProvider);
            SyncPairSettings syncPair = CreateSyncPair(root);

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                adapter.ConnectSyncRoot(syncPair, new RecordingCallbackHandler()));

            Assert.Multiple(() =>
            {
                Assert.That(
                    operations,
                    Is.EqualTo(new[] { "storage-provider-register", "native-register" }));
                Assert.That(nativeApi.UnregisteredRoots, Is.Empty);
                Assert.That(storageProvider.UnregisteredSyncPairIds, Is.Empty);
                Assert.That(storageProvider.Registrations, Is.Not.Empty);
            });

            nativeApi.ConnectException = null;
            using WindowsCloudFilesConnection connection = adapter.ConnectSyncRoot(
                syncPair,
                new RecordingCallbackHandler());
            Assert.That(nativeApi.Registrations, Has.Count.EqualTo(2));
        }
    }
}
