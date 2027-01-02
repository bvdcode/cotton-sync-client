// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.App.Runners;

namespace Cotton.Sync.App.Tests.Runners
{
    public class SyncPairRequestQueueTests
    {
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void SupersedeRemoteCheck_KeepsCancelledRequestAndLocalEvidence(
            bool cancellationAssignedFirst, bool fullAlreadyQueued)
        {
            SyncPairRequestQueue queue = new(isBlocked: false);
            SyncRunRequest remote = SyncRunRequest.ForFull(SyncRunCause.RealtimeRemoteChange);
            LocalPathRename rename = new("original.txt", "renamed.txt");
            SyncRunRequest local = SyncRunRequest.ForLocalChangedPaths(
                ["downloaded.txt", "original.txt", "renamed.txt", "deleted.txt"], ["deleted.txt"],
                localRenames: [rename]);
            using CancellationTokenSource cancellation = new();
            Assert.That(queue.TryStart(remote), Is.True);
            if (cancellationAssignedFirst)
            {
                queue.SetActiveCancellation(cancellation);
            }
            if (fullAlreadyQueued)
            {
                Assert.That(queue.TryStart(remote), Is.False);
            }
            Assert.That(queue.TryStart(local), Is.False);
            if (!cancellationAssignedFirst)
            {
                queue.SetActiveCancellation(cancellation);
            }
            queue.RequeueSupersededRequest();
            queue.ClearActiveCancellation(cancellation);
            Assert.That(queue.CompletePassOrTakeQueued(), Is.True);
            SyncRunRequest pending = queue.GetActiveRequest();
            Assert.Multiple(() =>
            {
                Assert.That(cancellation.IsCancellationRequested, Is.True);
                Assert.That(pending.IsFull, Is.True);
                Assert.That(pending.Causes, Is.EqualTo(SyncRunCause.RealtimeRemoteChange | SyncRunCause.LocalChange));
                Assert.That(pending.LocalChangedPaths, Is.EqualTo(local.LocalChangedPaths));
                Assert.That(pending.LocalDeletedPaths, Is.EqualTo(local.LocalDeletedPaths));
                Assert.That(pending.LocalRenames, Is.EqualTo(new[] { rename }));
            });
            Assert.That(queue.CompletePassOrTakeQueued(), Is.False);
        }

        [TestCase(SyncRunCause.RealtimeRemoteChange, false)]
        [TestCase(SyncRunCause.RealtimeRemoteChange, true)]
        [TestCase(SyncRunCause.Periodic, false)]
        [TestCase(SyncRunCause.Periodic, true)]
        public void QueueFullAndLocalChange_PreservesPendingPathsAndRenameOrder(
            SyncRunCause fullCause, bool fullFirst)
        {
            SyncPairRequestQueue queue = new(isBlocked: false);
            Assert.That(queue.TryStart(SyncRunRequest.Full), Is.True);
            LocalPathRename first = new("original.pdf", "rename.tmp");
            LocalPathRename second = new("rename.tmp", "final.pdf");
            SyncRunRequest full = SyncRunRequest.ForFull(fullCause);
            SyncRunRequest local = SyncRunRequest.ForLocalChangedPaths(
                [first.SourcePath, second.TargetPath, "deleted.txt"], ["deleted.txt"],
                localRenames: [first, second]);
            if (fullFirst)
            {
                queue.TryStart(full);
                queue.TryStart(local);
            }
            else
            {
                queue.TryStart(local);
                queue.TryStart(full);
            }

            Assert.That(queue.CompletePassOrTakeQueued(), Is.True);
            SyncRunRequest pending = queue.GetActiveRequest();
            Assert.Multiple(() =>
            {
                Assert.That(pending.IsFull, Is.True);
                Assert.That(pending.LocalChangedPaths, Is.EqualTo(local.LocalChangedPaths));
                Assert.That(pending.LocalDeletedPaths, Is.EqualTo(local.LocalDeletedPaths));
                Assert.That(pending.LocalRenames, Is.EqualTo(new[] { first, second }));
            });
        }

        [Test]
        public void QueuePathsBeyondLimit_KeepsRenameEvidenceForFullReconcile()
        {
            SyncPairRequestQueue queue = new(isBlocked: false);
            queue.TryStart(SyncRunRequest.Full);
            LocalPathRename rename = new("original.pdf", "final.pdf");
            string[] paths = Enumerable.Range(0, SyncRunRequest.MaximumQueuedScopedPaths + 1)
                .Select(static index => $"file-{index}.txt").ToArray();
            queue.TryStart(SyncRunRequest.ForLocalChangedPaths(paths, [], localRenames: [rename]));
            queue.TryStart(SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.That(queue.CompletePassOrTakeQueued(), Is.True);
            SyncRunRequest pending = queue.GetActiveRequest();
            Assert.Multiple(() =>
            {
                Assert.That(pending.IsFull, Is.True);
                Assert.That(pending.LocalChangedPaths, Is.Empty);
                Assert.That(pending.Causes.HasFlag(SyncRunCause.LocalChangeOverflow), Is.True);
                Assert.That(pending.LocalRenames, Is.EqualTo(new[] { rename }));
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RetainedChanges_AreAppliedBeforeNewerRenames(bool filesWerePending)
        {
            SyncPairRequestQueue queue = new(isBlocked: false);
            LocalPathRename first = new("Folder", "Books");
            LocalPathRename second = new("Books", "Library");
            SyncRunRequest earlier = SyncRunRequest.ForLocalChangedPaths(["Folder", "Books"], [], localRenames: [first]);
            queue.TryStart(earlier);
            if (filesWerePending)
            {
                queue.RetainPendingFiles(SyncRunRequest.ForLocalChangedPaths(["Books"], [], localRenames: [first]));
                queue.CompletePassOrTakeQueued();
            }
            else
            {
                queue.FinishAfterFailure(new InvalidOperationException());
            }

            queue.TryStart(SyncRunRequest.ForLocalChangedPaths(["Books", "Library"], [], localRenames: [second])
                .Merge(SyncRunRequest.ForFull(SyncRunCause.Periodic)));

            Assert.That(queue.GetActiveRequest().LocalRenames, Is.EqualTo(new[] { first, second }));
        }

        [Test]
        public void PostponedAndFailedChanges_KeepTheRenameOrder()
        {
            SyncPairRequestQueue queue = new(isBlocked: false);
            LocalPathRename first = new("draft.txt", "plan.txt");
            LocalPathRename second = new("plan.txt", "final.txt");
            queue.TryStart(SyncRunRequest.ForLocalChangedPaths(["final.txt"], [], localRenames: [second]));
            queue.FinishAfterFailure(new InvalidOperationException());
            queue.RetainPendingFiles(SyncRunRequest.ForLocalChangedPaths(["plan.txt"], [], localRenames: [first]));

            queue.TryStart(SyncRunRequest.ForFull(SyncRunCause.Periodic));

            Assert.That(queue.GetActiveRequest().LocalRenames, Is.EqualTo(new[] { first, second }));
        }

        [TestCase("Books/plan.txt", "Books/final.txt")]
        [TestCase("Books", "Library")]
        public void PostponedChange_IsAppliedTogetherWithItsNextRename(string source, string target)
        {
            SyncPairRequestQueue queue = new(isBlocked: false);
            LocalPathRename first = new("Books/draft.txt", "Books/plan.txt");
            LocalPathRename second = new(source, target);
            queue.RetainPendingFiles(SyncRunRequest.ForLocalChangedPaths(
                ["Books/draft.txt", "Books/plan.txt"], [], localRenames: [first]));

            queue.TryStart(SyncRunRequest.ForLocalChangedPaths([source, target], [], localRenames: [second]));

            Assert.Multiple(() =>
            {
                Assert.That(queue.GetActiveRequest().LocalRenames, Is.EqualTo(new[] { first, second }));
                Assert.That(queue.HasPendingFiles, Is.False);
            });
        }

        [Test]
        public void RepeatedRequestAfterLostConnection_RunsOnlyOnce()
        {
            SyncPairRequestQueue queue = new(isBlocked: false);
            LocalPathRename first = new("Folder", "Books");
            LocalPathRename second = new("Books", "Library");
            SyncRunRequest failed = SyncRunRequest.ForLocalChangedPaths(["Folder", "Books"], [], localRenames: [first]);
            queue.TryStart(failed);
            queue.FinishAfterFailure(new HttpRequestException());

            queue.TryStart(SyncRunRequest.ForLocalChangedPaths(
                ["Folder", "Books", "Library"], [], localRenames: [first, second]));

            SyncRunRequest retry = queue.GetActiveRequest();
            Assert.Multiple(() =>
            {
                Assert.That(retry.LocalRenames, Is.EqualTo(new[] { first, second }));
                Assert.That(retry.LocalChangedPaths, Is.EquivalentTo(new[] { "Folder", "Books", "Library" }));
                Assert.That(queue.CompletePassOrTakeQueued(), Is.False);
            });
        }
    }
}
