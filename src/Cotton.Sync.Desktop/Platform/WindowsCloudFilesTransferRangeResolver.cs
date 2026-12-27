namespace Cotton.Sync.Desktop.Platform
{
    internal static class WindowsCloudFilesTransferRangeResolver
    {
        public const long Alignment = 4096;

        public static (long Offset, long Length) Resolve(
            WindowsCloudFilesFetchDataRequest request,
            long fileSize)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (fileSize < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(fileSize), "Cloud-file size cannot be negative.");
            }

            long requiredOffset = Math.Max(0, request.RequiredOffset);
            long requiredEnd = ResolveRequiredEnd(request, fileSize);
            if (requiredOffset > fileSize || requiredEnd < requiredOffset)
            {
                throw new InvalidOperationException("Cloud-file hydration requested an invalid data range.");
            }

            long transferOffset = AlignDown(requiredOffset);
            if (requiredEnd == requiredOffset)
            {
                return (transferOffset, 0);
            }

            long transferEnd = requiredEnd >= fileSize
                ? fileSize
                : AlignUpWithinFile(requiredEnd, fileSize);
            if (transferEnd < transferOffset)
            {
                throw new InvalidOperationException("Cloud-file hydration resolved an invalid transfer range.");
            }

            return (transferOffset, transferEnd - transferOffset);
        }

        public static bool CoversFullFile(
            WindowsCloudFilesFetchDataRequest request,
            long fileSize)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (fileSize < 0)
            {
                return false;
            }

            long requiredOffset = Math.Max(0, request.RequiredOffset);
            long requiredEnd = ResolveRequiredEnd(request, fileSize);
            return requiredOffset == 0 && requiredEnd >= fileSize;
        }

        public static (long Offset, long Length) ResolveFailure(
            WindowsCloudFilesFetchDataRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            long requiredOffset = Math.Max(0, request.RequiredOffset);
            if (request.FileSizeBytes >= 0 && requiredOffset <= request.FileSizeBytes)
            {
                return Resolve(request, request.FileSizeBytes);
            }

            long transferOffset = AlignDown(requiredOffset);
            if (request.RequiredLength <= 0)
            {
                return (transferOffset, 0);
            }

            long requiredEnd = request.RequiredLength > long.MaxValue - requiredOffset
                ? long.MaxValue
                : requiredOffset + request.RequiredLength;
            long transferEnd = AlignUp(requiredEnd);
            if (transferEnd < transferOffset)
            {
                return (transferOffset, 0);
            }

            return (transferOffset, transferEnd - transferOffset);
        }

        private static long ResolveRequiredEnd(
            WindowsCloudFilesFetchDataRequest request,
            long fileSize)
        {
            long requiredOffset = Math.Max(0, request.RequiredOffset);
            if (request.RequiredLength < 0)
            {
                return fileSize;
            }

            if (requiredOffset >= fileSize || request.RequiredLength >= fileSize - requiredOffset)
            {
                return fileSize;
            }

            return requiredOffset + request.RequiredLength;
        }

        private static long AlignDown(long value)
        {
            return value - value % Alignment;
        }

        private static long AlignUpWithinFile(long value, long fileSize)
        {
            long remainder = value % Alignment;
            if (remainder == 0)
            {
                return value;
            }

            long increment = Alignment - remainder;
            return value > fileSize - increment ? fileSize : value + increment;
        }

        private static long AlignUp(long value)
        {
            long remainder = value % Alignment;
            if (remainder == 0)
            {
                return value;
            }

            long increment = Alignment - remainder;
            return value > long.MaxValue - increment ? long.MaxValue : value + increment;
        }
    }
}
