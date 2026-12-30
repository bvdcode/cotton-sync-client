// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;

namespace Cotton.Sync.Tests.Local
{
    public class LocalFileScannerCancellationTests
    {
        [Test]
        public async Task ScanTreeMetadataAsync_StopsWhenProgressCancelsScan()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-local-scan-cancel", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "first.txt"), "first");
            await File.WriteAllTextAsync(Path.Combine(root, "second.txt"), "second");
            using CancellationTokenSource cancellation = new();
            CancelAfterFirstFileProgress progress = new(cancellation);

            try
            {
                LocalFileScanner scanner = new();

                Assert.ThrowsAsync<OperationCanceledException>(
                    () => scanner.ScanTreeMetadataAsync(root, progress, cancellation.Token));
                Assert.That(progress.FileProgressReports, Is.EqualTo(1));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private class CancelAfterFirstFileProgress(CancellationTokenSource cancellation) : IProgress<LocalTreeScanProgress>
        {
            private readonly CancellationTokenSource _cancellation = cancellation;

            public int FileProgressReports { get; private set; }

            public void Report(LocalTreeScanProgress value)
            {
                if (value.CurrentPath is not null)
                {
                    FileProgressReports++;
                    if (FileProgressReports == 1)
                    {
                        _cancellation.Cancel();
                    }
                }
            }
        }
    }
}
