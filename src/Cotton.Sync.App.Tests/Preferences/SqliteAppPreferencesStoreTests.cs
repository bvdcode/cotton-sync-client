// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Cotton.Sync.App.Preferences;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.App.State;

namespace Cotton.Sync.App.Tests.Preferences
{
    public class SqliteAppPreferencesStoreTests
    {
        private string _tempDirectory = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "cotton-sync-app-tests", Guid.NewGuid().ToString("N"));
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
        public async Task InitializeAsync_UpgradesExistingSettingsToAdaptiveWithoutChangingOtherPreferences()
        {
            SqliteAppPreferencesStore store = CreateStore();
            await store.InitializeAsync();
            await store.SaveAsync(new AppPreferences { RememberedUsername = "sample", EnableNotifications = false });
            await using (SyncAppDbContext context = new SqliteSyncAppDbContextFactory(DatabasePath()).Create())
            {
                await context.Database.MigrateAsync("20260822015346_AdoptBaseEntities");
            }

            await store.InitializeAsync();
            AppPreferences upgraded = await store.GetAsync();

            Assert.Multiple(() =>
            {
                Assert.That(upgraded.Bandwidth.Mode, Is.EqualTo(BandwidthMode.Adaptive));
                Assert.That(upgraded.RememberedUsername, Is.EqualTo("sample"));
                Assert.That(upgraded.EnableNotifications, Is.False);
            });
        }

        [Test]
        public async Task SaveBandwidthAsync_PreservesBothKindsOfSettingsAcrossReopenAndStaleGeneralSave()
        {
            SqliteAppPreferencesStore store = CreateStore();
            await store.InitializeAsync();
            AppPreferences original = await store.GetAsync();
            BandwidthPreferences limits = new(BandwidthMode.Manual, 500, 12);
            await store.SaveBandwidthAsync(limits);
            original.ThemeMode = AppThemeMode.Light;
            await store.SaveAsync(original);

            SqliteAppPreferencesStore reopened = CreateStore();
            await reopened.InitializeAsync();
            AppPreferences saved = await reopened.GetAsync();
            Assert.Multiple(() =>
            {
                Assert.That(original.Bandwidth.Mode, Is.EqualTo(BandwidthMode.Adaptive));
                Assert.That(saved.Bandwidth, Is.EqualTo(limits));
                Assert.That(saved.ThemeMode, Is.EqualTo(AppThemeMode.Light));
            });
        }

        [TestCase(BandwidthMode.Adaptive, 0, 25)]
        [TestCase(BandwidthMode.Manual, 1, 10001)]
        [TestCase((BandwidthMode)15, 10, 10)]
        public void BandwidthPreferences_RejectsInvalidValues(BandwidthMode mode, int down, int up)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new BandwidthPreferences(mode, down, up));
        }

        [Test]
        public async Task GetAsync_ReturnsDefaultsForNewDatabase()
        {
            SqliteAppPreferencesStore store = CreateStore();
            await store.InitializeAsync();

            AppPreferences preferences = await store.GetAsync();

            Assert.Multiple(() =>
            {
                Assert.That(preferences.RememberedServerUrl, Is.Null);
                Assert.That(preferences.RememberedUsername, Is.Null);
                Assert.That(preferences.StartWithOperatingSystem, Is.True);
                Assert.That(preferences.StartMinimizedToTray, Is.False);
                Assert.That(preferences.EnableNotifications, Is.True);
                Assert.That(preferences.ThemeMode, Is.EqualTo(AppThemeMode.Dark));
            });
        }

        [Test]
        public async Task SaveAsync_RoundtripsAfterReopen()
        {
            string databasePath = DatabasePath();
            SqliteAppPreferencesStore firstStore = new SqliteAppPreferencesStore(databasePath);
            await firstStore.InitializeAsync();
            AppPreferences expected = new AppPreferences
            {
                RememberedServerUrl = new Uri("https://cotton.example.test/"),
                RememberedUsername = "desktop@example.test",
                StartWithOperatingSystem = true,
                StartMinimizedToTray = true,
                EnableNotifications = false,
                ThemeMode = AppThemeMode.Dark,
                CreatedAtUtc = new DateTime(2026, 6, 3, 10, 0, 0, DateTimeKind.Utc),
                UpdatedAtUtc = new DateTime(2026, 6, 3, 10, 1, 0, DateTimeKind.Utc),
            };

            DateTime saveStartedAt = DateTime.UtcNow;
            await firstStore.SaveAsync(expected);
            DateTime saveCompletedAt = DateTime.UtcNow;

            SqliteAppPreferencesStore secondStore = new SqliteAppPreferencesStore(databasePath);
            await secondStore.InitializeAsync();
            AppPreferences actual = await secondStore.GetAsync();

            Assert.Multiple(() =>
            {
                Assert.That(actual.RememberedServerUrl, Is.EqualTo(expected.RememberedServerUrl));
                Assert.That(actual.RememberedUsername, Is.EqualTo(expected.RememberedUsername));
                Assert.That(actual.StartWithOperatingSystem, Is.True);
                Assert.That(actual.StartMinimizedToTray, Is.True);
                Assert.That(actual.EnableNotifications, Is.False);
                Assert.That(actual.ThemeMode, Is.EqualTo(AppThemeMode.Dark));
                Assert.That(actual.CreatedAtUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
                Assert.That(actual.UpdatedAtUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
                Assert.That(actual.CreatedAtUtc, Is.InRange(saveStartedAt, saveCompletedAt));
                Assert.That(actual.UpdatedAtUtc, Is.InRange(actual.CreatedAtUtc, saveCompletedAt));
            });
        }

        [Test]
        public async Task SaveAsync_RejectsRelativeServerUrl()
        {
            SqliteAppPreferencesStore store = CreateStore();
            await store.InitializeAsync();
            AppPreferences preferences = new AppPreferences
            {
                RememberedServerUrl = new Uri("/cotton", UriKind.Relative),
            };

            ArgumentException? exception = Assert.ThrowsAsync<ArgumentException>(
                async () => await store.SaveAsync(preferences));

            Assert.Multiple(() =>
            {
                Assert.That(exception, Is.Not.Null);
                Assert.That(exception!.ParamName, Is.EqualTo("serverUrl"));
            });
        }

        [Test]
        public async Task StoresSyncPairsAndPreferencesInSameDatabase()
        {
            string databasePath = DatabasePath();
            SqliteSyncPairSettingsStore syncPairStore = new SqliteSyncPairSettingsStore(databasePath);
            SqliteAppPreferencesStore preferencesStore = new SqliteAppPreferencesStore(databasePath);
            SyncPairSettings syncPair = CreatePair("/home/user/Cotton");
            await syncPairStore.InitializeAsync();
            await syncPairStore.UpsertAsync(syncPair);
            await preferencesStore.InitializeAsync();

            await preferencesStore.SaveAsync(new AppPreferences
            {
                RememberedServerUrl = new Uri("https://cotton.example.test/"),
            });

            SyncPairSettings? persistedSyncPair = await syncPairStore.GetAsync(syncPair.Id);
            AppPreferences persistedPreferences = await preferencesStore.GetAsync();
            Assert.Multiple(() =>
            {
                Assert.That(persistedSyncPair, Is.Not.Null);
                Assert.That(persistedPreferences.RememberedServerUrl, Is.EqualTo(new Uri("https://cotton.example.test/")));
            });
        }

        [Test]
        public async Task InitializeAsync_SerializesConcurrentStoresSharingDatabase()
        {
            string databasePath = DatabasePath();
            Task[] migrations = Enumerable.Range(0, 12)
                .Select(index => index % 2 == 0
                    ? new SqliteAppPreferencesStore(databasePath).InitializeAsync()
                    : new SqliteSyncPairSettingsStore(databasePath).InitializeAsync())
                .ToArray();

            await Task.WhenAll(migrations);

            SqliteSyncPairSettingsStore syncPairStore = new SqliteSyncPairSettingsStore(databasePath);
            SqliteAppPreferencesStore preferencesStore = new SqliteAppPreferencesStore(databasePath);
            SyncPairSettings syncPair = CreatePair("/home/user/Cotton");
            await syncPairStore.UpsertAsync(syncPair);
            await preferencesStore.SaveAsync(new AppPreferences
            {
                RememberedServerUrl = new Uri("https://cotton.example.test/"),
            });

            SyncPairSettings? persistedSyncPair = await syncPairStore.GetAsync(syncPair.Id);
            AppPreferences persistedPreferences = await preferencesStore.GetAsync();
            Assert.Multiple(() =>
            {
                Assert.That(persistedSyncPair, Is.Not.Null);
                Assert.That(persistedPreferences.RememberedServerUrl, Is.EqualTo(new Uri("https://cotton.example.test/")));
            });
        }

        [Test]
        public void DbContextFactory_UsesBusyTimeoutAndDisablesPooling()
        {
            SqliteSyncAppDbContextFactory contextFactory = new(DatabasePath());
            DbConnectionStringBuilder connectionString = new()
            {
                ConnectionString = contextFactory.CreateConnectionString(),
            };

            Assert.Multiple(() =>
            {
                Assert.That(connectionString["Data Source"], Is.EqualTo(DatabasePath()));
                Assert.That(connectionString["Default Timeout"], Is.EqualTo("5"));
                Assert.That(connectionString["Pooling"], Is.EqualTo("False"));
            });
        }

        [Test]
        public async Task DbContextFactory_SerializesConcurrentWritesForSameDatabase()
        {
            SqliteSyncAppDbContextFactory contextFactory = new(DatabasePath());
            TaskCompletionSource firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource secondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);

            Task firstWrite = contextFactory.ExecuteWriteAsync(
                async (_, _) =>
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.ConfigureAwait(false);
                },
                CancellationToken.None);
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task secondWrite = contextFactory.ExecuteWriteAsync(
                (_, _) =>
                {
                    secondEntered.TrySetResult();
                    return Task.CompletedTask;
                },
                CancellationToken.None);

            await Task.Delay(100);
            Assert.That(secondEntered.Task.IsCompleted, Is.False);

            releaseFirst.TrySetResult();
            await Task.WhenAll(firstWrite, secondWrite).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.That(secondEntered.Task.IsCompleted, Is.True);
        }

        [Test]
        public async Task SaveAsync_TrimsRememberedUsername()
        {
            SqliteAppPreferencesStore store = CreateStore();
            await store.InitializeAsync();

            await store.SaveAsync(new AppPreferences
            {
                RememberedUsername = "  desktop@example.test  ",
            });

            AppPreferences preferences = await store.GetAsync();

            Assert.That(preferences.RememberedUsername, Is.EqualTo("desktop@example.test"));
        }

        private SqliteAppPreferencesStore CreateStore()
        {
            return new SqliteAppPreferencesStore(DatabasePath());
        }

        private string DatabasePath()
        {
            return Path.Combine(_tempDirectory, "settings.sqlite");
        }

        private static SyncPairSettings CreatePair(string localRootPath)
        {
            return new SyncPairSettings
            {
                Id = Guid.NewGuid(),
                DisplayName = "Documents",
                LocalRootPath = localRootPath,
                RemoteRootNodeId = Guid.NewGuid(),
                RemoteDisplayPath = "/Documents",
                IsEnabled = true,
                Mode = SyncPairMode.FullMirror,
                CreatedAtUtc = new DateTime(2026, 6, 3, 10, 0, 0, DateTimeKind.Utc),
                UpdatedAtUtc = new DateTime(2026, 6, 3, 10, 0, 0, DateTimeKind.Utc),
            };
        }
    }
}
