using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesRegistrationManagerTests
    {
        private const int PathNotFoundHResult = unchecked((int)0x80070003);
        private readonly string _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "cotton-registration-manager-" + Guid.NewGuid().ToString("N"));

        [SetUp]
        public void SetUp()
        {
            Directory.CreateDirectory(_tempDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }

        [Test]
        public void EnsureRegistered_WhenNativeRegistrationFails_RollsBackNewStorageProviderRegistration()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations)
            {
                RegisterException = new WindowsCloudFilesNativeException(
                    "CfRegisterSyncRoot",
                    unchecked((int)0x8007017C)),
            };
            FakeStorageProviderRegistrar storageProvider = new(operations);
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);
            string root = CreateRoot();
            Guid syncPairId = Guid.NewGuid();

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                manager.EnsureRegistered(syncPairId.ToString(), root, [1, 2, 3]));

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(new[]
                {
                    "storage-register",
                    "native-register",
                    "storage-unregister",
                }));
                Assert.That(storageProvider.Registrations, Is.Empty);
            });
        }

        [Test]
        public void EnsureRegistered_WhenNativeRegistrationFails_RestoresChangedStorageProviderRoot()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations)
            {
                RegisterException = new WindowsCloudFilesNativeException(
                    "CfRegisterSyncRoot",
                    unchecked((int)0x8007017C)),
            };
            FakeStorageProviderRegistrar storageProvider = new(operations);
            Guid syncPairId = Guid.NewGuid();
            string previousRoot = CreateRoot();
            string currentRoot = CreateRoot();
            storageProvider.Registrations.Add(new WindowsStorageProviderSyncRootRegistration(
                syncPairId,
                previousRoot,
                WindowsCloudFilesProviderMetadata.ResolveVersion(),
                WindowsStorageProviderSyncRootRegistrar.ResolveDefaultIconResource()));
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                manager.EnsureRegistered(syncPairId.ToString(), currentRoot, [1, 2, 3]));

            Assert.Multiple(() =>
            {
                Assert.That(
                    operations,
                    Is.EqualTo(new[]
                    {
                        "storage-register",
                        "native-register",
                        "storage-unregister",
                        "storage-register",
                    }));
                Assert.That(storageProvider.Registrations, Has.Count.EqualTo(1));
                Assert.That(storageProvider.Registrations[0].LocalRootPath, Is.EqualTo(previousRoot));
            });
        }

        [Test]
        public void EnsureRegistered_WhenExistingRootOnlyDiffersByCase_PreservesRegistrationOnFailure()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations)
            {
                RegisterException = new WindowsCloudFilesNativeException(
                    "CfRegisterSyncRoot",
                    unchecked((int)0x8007017C)),
            };
            FakeStorageProviderRegistrar storageProvider = new(operations);
            Guid syncPairId = Guid.NewGuid();
            string currentRoot = CreateRoot();
            string existingRoot = currentRoot.ToUpperInvariant();
            storageProvider.Registrations.Add(new WindowsStorageProviderSyncRootRegistration(
                syncPairId,
                existingRoot,
                WindowsCloudFilesProviderMetadata.ResolveVersion(),
                WindowsStorageProviderSyncRootRegistrar.ResolveDefaultIconResource()));
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                manager.EnsureRegistered(syncPairId.ToString(), currentRoot, [1, 2, 3]));

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(new[] { "storage-register", "native-register" }));
                Assert.That(storageProvider.Registrations, Has.Count.EqualTo(1));
                Assert.That(storageProvider.Registrations[0].LocalRootPath, Is.EqualTo(currentRoot));
            });
        }

        [Test]
        public void EnsureRegistered_WhenRootIsAlreadyCached_DoesNotRegisterAgain()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations);
            FakeStorageProviderRegistrar storageProvider = new(operations);
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);
            string root = CreateRoot();
            Guid syncPairId = Guid.NewGuid();

            bool firstRegistration = manager.EnsureRegistered(syncPairId.ToString(), root, [1]);
            bool secondRegistration = manager.EnsureRegistered(syncPairId.ToString(), root, [2]);

            Assert.Multiple(() =>
            {
                Assert.That(firstRegistration, Is.True);
                Assert.That(secondRegistration, Is.False);
                Assert.That(operations, Is.EqualTo(new[] { "storage-register", "native-register" }));
            });
        }

        [Test]
        public void Connect_AfterInterruptedUnregister_RegistersRootAgain()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations);
            FakeStorageProviderRegistrar storageProvider = new(operations)
            {
                UnregisterException = new TimeoutException("Windows shell helper timed out."),
            };
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);
            SyncPairSettings syncPair = new()
            {
                Id = Guid.NewGuid(),
                LocalRootPath = CreateRoot(),
                RemoteRootNodeId = Guid.NewGuid(),
                Mode = SyncPairMode.WindowsVirtualFiles,
            };
            manager.Connect(syncPair, new NoOpCallbackHandler()).Dispose();
            Assert.Throws<TimeoutException>(() => manager.Unregister(syncPair));
            operations.Clear();

            manager.Connect(syncPair, new NoOpCallbackHandler()).Dispose();

            Assert.That(operations, Is.EqualTo(new[] { "storage-register", "native-register", "native-connect" }));
        }

        [Test]
        public void Unregister_WhenNativeRootIsMissing_RemovesStorageProviderRegistration()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations)
            {
                UnregisterException = new WindowsCloudFilesNativeException(
                    "CfUnregisterSyncRoot",
                    PathNotFoundHResult),
            };
            FakeStorageProviderRegistrar storageProvider = new(operations);
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);
            string root = CreateRoot();
            SyncPairSettings syncPair = new()
            {
                Id = Guid.NewGuid(),
                LocalRootPath = root,
                Mode = SyncPairMode.WindowsVirtualFiles,
            };
            storageProvider.Registrations.Add(new WindowsStorageProviderSyncRootRegistration(
                syncPair.Id,
                root,
                WindowsCloudFilesProviderMetadata.ResolveVersion(),
                WindowsStorageProviderSyncRootRegistrar.ResolveDefaultIconResource()));

            manager.Unregister(syncPair);

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(new[]
                {
                    "native-unregister",
                    "storage-unregister",
                }));
                Assert.That(storageProvider.Registrations, Is.Empty);
            });
        }

        [Test]
        public void Connect_WhenNativeConnectionFails_RollsBackNewRegistrations()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations)
            {
                ConnectException = new WindowsCloudFilesNativeException(
                    "CfConnectSyncRoot",
                    unchecked((int)0x8007017C)),
            };
            FakeStorageProviderRegistrar storageProvider = new(operations);
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);
            string root = CreateRoot();
            SyncPairSettings syncPair = new()
            {
                Id = Guid.NewGuid(),
                LocalRootPath = root,
                RemoteRootNodeId = Guid.NewGuid(),
                Mode = SyncPairMode.WindowsVirtualFiles,
            };

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                manager.Connect(syncPair, new NoOpCallbackHandler()));

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(new[]
                {
                    "storage-register",
                    "native-register",
                    "native-connect",
                    "native-unregister",
                    "storage-unregister",
                }));
                Assert.That(storageProvider.Registrations, Is.Empty);
            });
        }

        [Test]
        public void Connect_WhenNativeConnectionFails_RestoresChangedStorageProviderRoot()
        {
            List<string> operations = [];
            FakeNativeApi nativeApi = new(operations)
            {
                ConnectException = new WindowsCloudFilesNativeException(
                    "CfConnectSyncRoot",
                    unchecked((int)0x8007017C)),
            };
            FakeStorageProviderRegistrar storageProvider = new(operations);
            Guid syncPairId = Guid.NewGuid();
            string previousRoot = CreateRoot();
            string currentRoot = CreateRoot();
            storageProvider.Registrations.Add(new WindowsStorageProviderSyncRootRegistration(
                syncPairId,
                previousRoot,
                WindowsCloudFilesProviderMetadata.ResolveVersion(),
                WindowsStorageProviderSyncRootRegistrar.ResolveDefaultIconResource()));
            WindowsCloudFilesRegistrationManager manager = CreateManager(nativeApi, storageProvider);
            SyncPairSettings syncPair = new()
            {
                Id = syncPairId,
                LocalRootPath = currentRoot,
                RemoteRootNodeId = Guid.NewGuid(),
                Mode = SyncPairMode.WindowsVirtualFiles,
            };

            Assert.Throws<WindowsCloudFilesNativeException>(() =>
                manager.Connect(syncPair, new NoOpCallbackHandler()));

            Assert.Multiple(() =>
            {
                Assert.That(
                    operations,
                    Is.EqualTo(new[]
                    {
                        "storage-register",
                        "native-register",
                        "native-connect",
                        "native-unregister",
                        "storage-unregister",
                        "storage-register",
                    }));
                Assert.That(storageProvider.Registrations, Has.Count.EqualTo(1));
                Assert.That(storageProvider.Registrations[0].LocalRootPath, Is.EqualTo(previousRoot));
            });
        }

        private WindowsCloudFilesRegistrationManager CreateManager(
            FakeNativeApi nativeApi,
            FakeStorageProviderRegistrar storageProvider)
        {
            return new WindowsCloudFilesRegistrationManager(
                new WindowsVirtualFilesRootSafetyPolicy(
                    getCurrentDirectory: () => Path.GetPathRoot(_tempDirectory)!),
                nativeApi,
                storageProvider,
                new WindowsCloudFilesDiagnostics());
        }

        private string CreateRoot()
        {
            string root = Path.Combine(_tempDirectory, "root-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

    }
}
