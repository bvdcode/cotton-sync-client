// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public class WindowsPinnedFileListingTests
    {
        [Test]
        public void MayBePinned_RequiresAnIndividualCheckOnlyWhenFolderCannotBeListed()
        {
            string root = Path.Combine(Path.GetTempPath(), "cotton-pinned-listing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "regular.txt"), "content");
                WindowsPinnedFileListing listing = new();
                Assert.Multiple(() =>
                {
                    Assert.That(listing.MayBePinned(Path.Combine(root, "regular.txt")), Is.False);
                    Assert.That(listing.MayBePinned(Path.Combine(root, "missing.txt")), Is.False);
                    Assert.That(listing.MayBePinned(Path.Combine(root, "missing", "file.txt")), Is.True);
                });
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
