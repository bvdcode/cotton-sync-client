// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;
using Cotton.Sync.Local;

namespace Cotton.Sync.App.Tests.Runners
{
    public partial class SyncEnginePairWorkTests
    {
        [TestCase("The file changed during scanning.")]
        [TestCase("The cloud file provider is not running.")]
        [TestCase("The process cannot access the file because it is being used by another process.")]
        public void RunOnceAsync_ReportsActualDeferredReasonWithoutAssumingOpenApplications(string reason)
        {
            SyncRunResult result = new();
            result.RecordDeferredLocalPath("Documents/report.txt");
            result.Activities.Add(new SyncActivity
            {
                Kind = SyncActivityKind.Skipped,
                RelativePath = "Documents/report.txt",
                Details = reason,
            });
            FakeSyncEngine engine = new() { ResultToReturn = result };
            SyncEnginePairWork work = new(engine, delayAsync: (_, _) => Task.CompletedTask);

            LocalFilesPendingException? exception = Assert.ThrowsAsync<LocalFilesPendingException>(
                () => work.RunOnceAsync(CreateSyncPair(Guid.NewGuid())));
            Assert.Multiple(() =>
            {
                Assert.That(exception!.Message, Does.Contain(reason));
                Assert.That(exception.Message, Does.Contain("Documents/report.txt"));
                Assert.That(exception.Message, Does.Not.Contain("Close applications"));
                Assert.That(engine.RunOnceCallCount, Is.EqualTo(4));
            });
        }

        [Test]
        public void RunOnceAsync_RetriesPostponedDeletionsAsDeletions()
        {
            SyncRunResult result = new();
            result.RecordDeferredLocalPath("Documents/deleted.txt");
            result.RecordDeferredLocalPath("Removed/report.txt");
            result.RecordDeferredLocalPath("Documents/new.txt");
            FakeSyncEngine engine = new() { ResultToReturn = result };
            SyncEnginePairWork work = new(engine, delayAsync: (_, _) => Task.CompletedTask);
            SyncRunRequest request = SyncRunRequest.ForLocalChangedPaths(
                ["Documents/new.txt"], ["Documents/deleted.txt", "Documents/done.txt", "Removed"]);

            LocalFilesPendingException? exception = Assert.ThrowsAsync<LocalFilesPendingException>(
                () => work.RunOnceAsync(CreateSyncPair(Guid.NewGuid()), request));

            string[] postponed = ["Documents/deleted.txt", "Removed"];
            Assert.Multiple(() =>
            {
                Assert.That(
                    engine.OptionsHistory.Skip(1).Select(options => options!.Scope.LocalDeletedPaths),
                    Is.All.EqualTo(postponed));
                Assert.That(exception!.RetryRequest.LocalDeletedPaths, Is.EqualTo(postponed));
                Assert.That(exception.RetryRequest.LocalChangedPaths, Does.Not.Contain("Documents/done.txt"));
            });
        }

        [Test]
        public void RunOnceAsync_RetriesWithTheNewPlaceWhenFolderMovesDuringSync()
        {
            FakeSyncEngine engine = new() { Failure = new LocalFolderMovedException("Archive") };
            SyncEnginePairWork work = new(engine);
            SyncRunRequest request = SyncRunRequest.ForLocalChangedPaths(
                ["Books"], [], localRenames: [new LocalPathRename("Drafts", "Books")]);

            LocalFilesPendingException? exception = Assert.ThrowsAsync<LocalFilesPendingException>(
                () => work.RunOnceAsync(CreateSyncPair(Guid.NewGuid()), request));

            Assert.Multiple(() =>
            {
                Assert.That(exception!.RelativePath, Is.EqualTo("Archive"));
                Assert.That(exception.RetryRequest.LocalChangedPaths, Is.EqualTo(new[] { "Archive", "Books" }));
                Assert.That(exception.RetryRequest.LocalRenames, Is.EqualTo(request.LocalRenames));
                Assert.That(exception.InnerException, Is.SameAs(engine.Failure));
            });
        }
    }
}
