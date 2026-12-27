using Cotton.Sync.Desktop.Platform;

namespace Cotton.Sync.Desktop.Tests.Platform
{
    public class WindowsCloudFilesTransferRangeResolverTests
    {
        [Test]
        public void Resolve_AlignsOffsetAndLengthBeforeEndOfFile()
        {
            WindowsCloudFilesFetchDataRequest request = CreateRequest(fileSize: 10000, offset: 4098, length: 6);

            (long offset, long length) = WindowsCloudFilesTransferRangeResolver.Resolve(request, 10000);

            Assert.That(offset, Is.EqualTo(4096));
            Assert.That(length, Is.EqualTo(4096));
        }

        [Test]
        public void Resolve_AllowsUnalignedLengthWhenRangeEndsAtEndOfFile()
        {
            WindowsCloudFilesFetchDataRequest request = CreateRequest(fileSize: 5000, offset: 4098, length: 6);

            (long offset, long length) = WindowsCloudFilesTransferRangeResolver.Resolve(request, 5000);

            Assert.That(offset, Is.EqualTo(4096));
            Assert.That(length, Is.EqualTo(904));
        }

        [Test]
        public void Resolve_UsesAlignedZeroLengthRangeForEmptyRequest()
        {
            WindowsCloudFilesFetchDataRequest request = CreateRequest(fileSize: 10000, offset: 4098, length: 0);

            (long offset, long length) = WindowsCloudFilesTransferRangeResolver.Resolve(request, 10000);

            Assert.That(offset, Is.EqualTo(4096));
            Assert.That(length, Is.Zero);
        }

        [Test]
        public void ResolveFailure_UsesAlignedRangeWhenFileSizeIsUnavailable()
        {
            WindowsCloudFilesFetchDataRequest request = CreateRequest(fileSize: -1, offset: 4, length: 6);

            (long offset, long length) = WindowsCloudFilesTransferRangeResolver.ResolveFailure(request);

            Assert.That(offset, Is.Zero);
            Assert.That(length, Is.EqualTo(4096));
        }

        [Test]
        public void Failure_UsesAlignedRangeFromKnownFileSize()
        {
            WindowsCloudFilesFetchDataRequest request = CreateRequest(fileSize: 10000, offset: 4098, length: 6);

            WindowsCloudFilesTransferData failure = WindowsCloudFilesTransferData.Failure(request);

            Assert.That(failure.Offset, Is.EqualTo(4096));
            Assert.That(failure.Length, Is.EqualTo(4096));
        }

        [Test]
        public void Resolve_RejectsOffsetPastEndOfFile()
        {
            WindowsCloudFilesFetchDataRequest request = CreateRequest(fileSize: 100, offset: 101, length: 1);

            Assert.That(
                () => WindowsCloudFilesTransferRangeResolver.Resolve(request, 100),
                Throws.TypeOf<InvalidOperationException>());
        }

        private static WindowsCloudFilesFetchDataRequest CreateRequest(
            long fileSize,
            long offset,
            long length)
        {
            return new WindowsCloudFilesFetchDataRequest(
                new WindowsCloudFilesConnectionKey(1),
                new WindowsCloudFilesTransferKey(2),
                new WindowsCloudFilesRequestKey(3),
                [],
                fileSize,
                offset,
                length,
                offset,
                length,
                null,
                0);
        }
    }
}
