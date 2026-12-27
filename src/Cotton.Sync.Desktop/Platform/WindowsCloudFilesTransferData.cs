// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Platform
{
    internal record WindowsCloudFilesTransferData(
        WindowsCloudFilesConnectionKey ConnectionKey,
        WindowsCloudFilesTransferKey TransferKey,
        WindowsCloudFilesRequestKey RequestKey,
        byte[] Buffer,
        long Offset,
        long Length,
        int CompletionStatus)
    {
        public const int StatusSuccess = WindowsCloudFilesStatus.Success;
        public const int StatusUnsuccessful = WindowsCloudFilesStatus.CloudFileUnsuccessful;

        public static WindowsCloudFilesTransferData Success(
            WindowsCloudFilesFetchDataRequest request,
            byte[] buffer,
            long offset,
            long length)
        {
            return new WindowsCloudFilesTransferData(
                request.ConnectionKey,
                request.TransferKey,
                request.RequestKey,
                buffer,
                offset,
                length,
                StatusSuccess);
        }

        public static WindowsCloudFilesTransferData Failure(WindowsCloudFilesFetchDataRequest request)
        {
            (long offset, long length) = WindowsCloudFilesTransferRangeResolver.ResolveFailure(request);
            return new WindowsCloudFilesTransferData(
                request.ConnectionKey,
                request.TransferKey,
                request.RequestKey,
                [],
                offset,
                length,
                StatusUnsuccessful);
        }
    }
}
