// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Files;
using Cotton.Sync.Local;
using Cotton.Sync.Remote;
using Cotton.Sync.State;

namespace Cotton.Sync.Tests
{
    public class SyncTransferPlannerTests
    {
        [TestCase(false, false, 0, 0)]
        [TestCase(true, false, 23, 11)]
        [TestCase(true, true, 23, 0)]
        public void EstimateSeparatesProgressFromSpaceThatCanBeReused(
            bool tracked, bool localChanged, long downloadBytes, long replacedLocalBytes)
        {
            SyncPair pair = new();
            LocalFileSnapshot local = new()
            {
                SizeBytes = 11,
                ContentHash = localChanged ? "local change" : "baseline",
            };
            RemoteFileSnapshot remote = new() { File = new NodeFileManifestDto { SizeBytes = 23, ContentHash = "remote change" } };
            SyncStateEntry? state = tracked
                ? new() { LocalContentHash = "baseline", RemoteContentHash = "baseline" }
                : null;

            Assert.That(
                SyncTransferPlanner.Estimate(pair, local, remote, state),
                Is.EqualTo((23L, downloadBytes, replacedLocalBytes)));
        }

        [TestCase(SyncPairMaterializationMode.FullMirror, 23)]
        [TestCase(SyncPairMaterializationMode.WindowsVirtualFiles, 0)]
        public void EstimateUsesThePairModeForUntrackedRemoteFiles(SyncPairMaterializationMode mode, long expectedBytes)
        {
            SyncPair pair = new() { MaterializationMode = mode };
            RemoteFileSnapshot remote = new() { File = new NodeFileManifestDto { SizeBytes = 23 } };

            Assert.That(SyncTransferPlanner.Estimate(pair, null, remote, null), Is.EqualTo((expectedBytes, expectedBytes, 0L)));
        }
    }
}
