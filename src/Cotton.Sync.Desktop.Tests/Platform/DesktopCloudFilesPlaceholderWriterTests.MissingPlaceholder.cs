// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class DesktopCloudFilesPlaceholderWriterTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void CreatePlaceholderAsync_ReportsPlaceholderThatLeftDuringTheRefresh(bool mustExist)
        {
            WindowsCloudFilesNativeException nativeFailure = new("CfOpenFileWithOplock", unchecked((int)0x80070002));
            DesktopCloudFilesPlaceholderWriter writer = new(
                rootSafety: CreateTestRootSafetyPolicy(),
                cloudFilesAdapter: new FakeCloudFilesAdapter { Exception = nativeFailure },
                getCapabilities: () => new(true, "Cloud Files available."));
            RemoteFilePlaceholderRequest request = CreateRequest(_tempDirectory) with { MustExist = mustExist };

            Exception? failure = Assert.CatchAsync(() => writer.CreatePlaceholderAsync(request));

            Assert.That(failure, mustExist
                ? Is.TypeOf<LocalPlaceholderMissingException>()
                : Is.TypeOf<RemoteFilePlaceholderUnavailableException>());
        }
    }
}
