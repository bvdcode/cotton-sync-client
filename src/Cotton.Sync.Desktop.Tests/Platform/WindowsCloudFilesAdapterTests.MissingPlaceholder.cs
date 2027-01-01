// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesAdapterTests
    {
        [Test]
        public void CreateFilePlaceholder_DoesNotRecreateMissingPlaceholderThatMustExist()
        {
            FakeCloudFilesNativeApi nativeApi = new();
            string root = Path.Combine(_tempDirectory, "root");
            WindowsCloudFilesAdapter adapter = new(CreatePolicy(), nativeApi);

            Assert.Throws<FileNotFoundException>(() => adapter.CreateFilePlaceholder(
                CreateRequest(root, "Projects/remote-only.txt") with { MustExist = true }));

            Assert.Multiple(() =>
            {
                Assert.That(nativeApi.Placeholders, Is.Empty);
                Assert.That(Directory.Exists(Path.Combine(root, "Projects")), Is.False);
            });
        }
    }
}
