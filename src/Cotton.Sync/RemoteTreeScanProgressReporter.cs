// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Remote;

namespace Cotton.Sync
{
    internal class RemoteTreeScanProgressReporter(SyncRunOptions options, DateTime startedAtUtc) : IProgress<RemoteTreeScanProgress>
    {
        private readonly SyncRunOptions _options = options;
        private readonly DateTime _startedAtUtc = startedAtUtc;

        public void Report(RemoteTreeScanProgress value)
        {
            ArgumentNullException.ThrowIfNull(value);
            int entriesScanned = value.FilesScanned + value.DirectoriesScanned;
            int? entriesExpected = value.EntriesExpected.HasValue
                ? Math.Max(value.EntriesExpected.Value, entriesScanned)
                : null;
            SyncRunProgressReporter.Report(
                _options,
                SyncRunProgressStage.ScanningRemote,
                entriesScanned,
                entriesExpected,
                value.CurrentPath,
                _startedAtUtc);
        }
    }
}
