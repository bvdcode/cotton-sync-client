// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public partial class WindowsCloudFilesAdapterTests
    {
        [Test]
        public void PlaceholderReader_ChecksEachParentDirectoryOnce()
        {
            string root = Path.Combine(_tempDirectory, "root");
            string directory = Path.Combine(root, "Projects");
            Directory.CreateDirectory(directory);
            FakeCloudFilesNativeApi nativeApi = new();
            nativeApi.PlaceholderIdentities[Path.Combine(directory, "first.txt")] = [1];
            List<string> checkedPaths = [];
            WindowsCloudFilesAdapter adapter = new(
                CreatePolicy(),
                nativeApi,
                isReparsePoint: path =>
                {
                    checkedPaths.Add(path);
                    return false;
                });
            IWindowsCloudFilesPlaceholderReader reader = adapter.CreatePlaceholderReader(CreateSyncPair(root));

            reader.GetState("Projects/first.txt");
            reader.GetIdentity("Projects/first.txt");
            reader.GetState("projects/second.txt");

            Assert.That(checkedPaths, Is.EqualTo(new[] { directory }));
        }

        [Test]
        public void PlaceholderReader_KeepsRejectingForeignReparsePoint()
        {
            string root = Path.Combine(_tempDirectory, "root");
            Directory.CreateDirectory(Path.Combine(root, "Linked"));
            WindowsCloudFilesAdapter adapter = new(
                CreatePolicy(),
                new FakeCloudFilesNativeApi(),
                isReparsePoint: _ => true,
                isCloudFilesReparsePoint: _ => false);
            IWindowsCloudFilesPlaceholderReader reader = adapter.CreatePlaceholderReader(CreateSyncPair(root));

            Assert.Multiple(() =>
            {
                Assert.That(() => reader.GetState("Linked/first.txt"), Throws.InvalidOperationException);
                Assert.That(() => reader.GetIdentity("Linked/first.txt"), Throws.InvalidOperationException);
            });
        }
    }
}
