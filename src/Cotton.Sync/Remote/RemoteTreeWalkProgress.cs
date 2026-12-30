// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Remote
{
    internal class RemoteTreeWalkProgress(IProgress<RemoteTreeScanProgress>? progress)
    {
        private readonly object _gate = new();
        private int _directoriesScanned;
        private int _entriesExpected;
        private int _filesScanned;
        private RemoteTreePageReadMetrics _pages = RemoteTreePageReadMetrics.Empty;

        public void Start()
        {
            lock (_gate)
            {
                Report();
            }
        }

        public void AddPage(RemoteTreePageReadResult page, bool isFirstPage)
        {
            lock (_gate)
            {
                _pages = new RemoteTreePageReadMetrics(
                    _pages.PagesScanned + 1,
                    _pages.PageReadLatencyTotal + page.Elapsed,
                    _pages.PageReadLatencyMax >= page.Elapsed ? _pages.PageReadLatencyMax : page.Elapsed,
                    page.Elapsed);
                if (isFirstPage)
                {
                    _entriesExpected += page.TotalCount;
                    Report();
                }
            }
        }

        public void AddDirectory(string relativePath)
        {
            lock (_gate)
            {
                _directoriesScanned++;
                RemoteTreeProgressReporter.ReportDirectory(
                    progress, _filesScanned, _directoriesScanned, _pages, relativePath, _entriesExpected);
            }
        }

        public void AddFile(string relativePath)
        {
            lock (_gate)
            {
                _filesScanned++;
                RemoteTreeProgressReporter.ReportFile(
                    progress, _filesScanned, _directoriesScanned, _pages, relativePath, _entriesExpected);
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                _entriesExpected = _filesScanned + _directoriesScanned;
                Report();
            }
        }

        private void Report()
        {
            progress?.Report(new RemoteTreeScanProgress(
                _filesScanned,
                _directoriesScanned,
                currentPath: null,
                _pages.PagesScanned,
                _pages.PageReadLatencyTotal,
                _pages.PageReadLatencyMax,
                _pages.LastPageReadLatency,
                _entriesExpected));
        }
    }
}
