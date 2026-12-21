// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Tests
{
    public class SyncRunResultTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void MissingOnlineOnlyFiles_MixedIssuesKeepTheOtherActionEvenAfterTruncation(bool root)
        {
            const string issue = "Remote deletion blocked.";
            SyncRunResult result = new();
            result.RecordActivity(SyncActivity.MissingOnlineOnlyFile("Books/report.pdf"), 0);
            if (root)
            {
                result.RecordActionRequired(issue);
            }
            else
            {
                result.RecordActivity(new SyncActivity { RequiresUserAction = true, Details = issue }, 0);
            }

            Assert.That(result.MissingOnlineOnlyPaths, Is.Empty);
            Assert.That(result.RequiresUserAction, Is.True);
            Assert.That(result.ActionRequiredMessage, Is.EqualTo(issue));
        }

        [Test]
        public void MissingOnlineOnlyFiles_OverflowDoesNotExposeAPartialRetry()
        {
            SyncRunResult result = new();
            for (int i = 0; i <= SyncRunScope.MaximumMissingOnlineOnlyPaths; i++)
            {
                result.RecordActivity(SyncActivity.MissingOnlineOnlyFile($"Media/{i}.mp4"), 0);
            }

            Assert.That(result.RequiresUserAction, Is.True);
            Assert.That(result.MissingOnlineOnlyPaths, Is.Empty);
            Assert.That(result.ActionRequiredMessage, Is.Not.Empty);
        }

        [Test]
        public void RecordActivity_CapsStoredActivitiesButKeepsActionRequiredSummary()
        {
            SyncRunResult result = new SyncRunResult();

            result.RecordActivity(
                new SyncActivity
                {
                    Kind = SyncActivityKind.Uploaded,
                    RelativePath = "Documents/first.txt",
                },
                maximumStoredActivities: 1);
            result.RecordActivity(
                new SyncActivity
                {
                    Kind = SyncActivityKind.Skipped,
                    RelativePath = "Documents/late-conflict.txt",
                    Details = "Conflict needs review.",
                    RequiresUserAction = true,
                },
                maximumStoredActivities: 1);

            Assert.Multiple(() =>
            {
                Assert.That(result.TotalActivityCount, Is.EqualTo(2));
                Assert.That(result.Activities, Has.Count.EqualTo(1));
                Assert.That(result.Activities.Single().RelativePath, Is.EqualTo("Documents/first.txt"));
                Assert.That(result.IsActivityListTruncated, Is.True);
                Assert.That(result.RequiresUserAction, Is.True);
                Assert.That(result.ActionRequiredMessage, Is.EqualTo("Conflict needs review."));
            });
        }

        [Test]
        public void RecordDeferredLocalPath_NormalizesAndDeduplicatesPaths()
        {
            SyncRunResult result = new SyncRunResult();

            result.RecordDeferredLocalPath("Hot/File.txt");
            result.RecordDeferredLocalPath("hot\\file.txt");

            Assert.Multiple(() =>
            {
                Assert.That(result.HasDeferredLocalPaths, Is.True);
                Assert.That(result.DeferredLocalPaths, Is.EqualTo(new[] { "Hot/File.txt" }));
            });
        }
    }
}
