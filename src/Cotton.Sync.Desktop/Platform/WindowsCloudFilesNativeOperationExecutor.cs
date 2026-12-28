// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesNativeOperationExecutor(
        IWindowsCloudFilesDiagnostics diagnostics,
        Action<TimeSpan> transientRetryDelay)
    {
        private const int HResultSharingViolation = unchecked((int)0x80070020);
        private const int HResultLockViolation = unchecked((int)0x80070021);
        private const int HResultFileSystemLimitation = unchecked((int)0x80070299);
        private const int HResultCloudFileUnsuccessful = unchecked((int)0x80070185);
        private static readonly TimeSpan[] TransientPathRetryDelays =
        [
            TimeSpan.FromMilliseconds(25),
            TimeSpan.FromMilliseconds(75),
            TimeSpan.FromMilliseconds(150),
        ];
        private static readonly TimeSpan[] TransientHydrationRetryDelays =
        [
            TimeSpan.FromMilliseconds(50),
            TimeSpan.FromMilliseconds(150),
            TimeSpan.FromMilliseconds(300),
            TimeSpan.FromMilliseconds(600),
        ];
        private static readonly TimeSpan[] TransientHydrationPathRetryDelays =
        [
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(4),
        ];

        public void ExecuteWithTransientPathRetry(
            Action operation,
            string operationName,
            string? syncPairId,
            string? localRootPath,
            string? relativePath)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    operation();
                    return;
                }
                catch (WindowsCloudFilesNativeException exception)
                    when (IsTransientPathOpenFailure(exception) && attempt < TransientPathRetryDelays.Length)
                {
                    diagnostics.Record(
                        operationName,
                        "retrying",
                        syncPairId,
                        localRootPath,
                        relativePath,
                        exception.Message,
                        exception.HResult);
                    transientRetryDelay(TransientPathRetryDelays[attempt]);
                }
            }
        }

        public void ExecuteWithTransientHydrationRetry(
            Action operation,
            string operationName,
            string? syncPairId,
            string? localRootPath,
            string? relativePath)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    operation();
                    return;
                }
                catch (WindowsCloudFilesNativeException exception)
                    when (exception.Operation == "CfHydratePlaceholder"
                        && exception.HResult == HResultCloudFileUnsuccessful
                        && attempt < TransientHydrationRetryDelays.Length)
                {
                    diagnostics.Record(
                        operationName,
                        "retrying",
                        syncPairId,
                        localRootPath,
                        relativePath,
                        exception.Message,
                        exception.HResult);
                    transientRetryDelay(TransientHydrationRetryDelays[attempt]);
                }
            }
        }

        public void ExecuteWithTransientHydrationPathRetry(
            Action operation,
            string operationName,
            string? syncPairId,
            string? localRootPath,
            string? relativePath)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    operation();
                    return;
                }
                catch (WindowsCloudFilesNativeException exception)
                    when (IsTransientPathOpenFailure(exception)
                        && attempt < TransientHydrationPathRetryDelays.Length)
                {
                    diagnostics.Record(
                        operationName,
                        "retrying",
                        syncPairId,
                        localRootPath,
                        relativePath,
                        exception.Message,
                        exception.HResult);
                    transientRetryDelay(TransientHydrationPathRetryDelays[attempt]);
                }
            }
        }

        public void RecordFailure(
            string operation,
            string? syncPairId,
            string? localRootPath,
            string? relativePath,
            Exception exception)
        {
            System.Diagnostics.Trace.TraceError(
                "Cloud Files operation {0} failed for {1}, path {2}: {3}",
                operation, syncPairId, relativePath, exception);
            diagnostics.Record(
                operation,
                "failed",
                syncPairId,
                localRootPath,
                relativePath,
                exception.Message,
                exception is WindowsCloudFilesNativeException nativeException ? nativeException.HResult : null);
        }

        public static bool IsSharingViolation(WindowsCloudFilesNativeException exception)
        {
            return exception.HResult is HResultSharingViolation or HResultLockViolation;
        }

        public static bool IsFileSystemLimitation(WindowsCloudFilesNativeException exception)
        {
            return exception.HResult == HResultFileSystemLimitation;
        }

        private static bool IsTransientPathOpenFailure(WindowsCloudFilesNativeException exception)
        {
            return exception.Operation == "CreateFile"
                && exception.IsMissingPath;
        }
    }
}
