// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.State;
using static Cotton.Sync.Desktop.Platform.WindowsCloudFilesPlaceholderFactory;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesPlaceholderReader(
        WindowsCloudFilesSyncRootRegistration registration,
        IWindowsCloudFilesNativeApi nativeApi,
        WindowsCloudFilesPathGuard pathGuard,
        WindowsCloudFilesNativeOperationExecutor operationExecutor) : IWindowsCloudFilesPlaceholderReader
    {
        private readonly HashSet<string> _checkedDirectories = new(StringComparer.OrdinalIgnoreCase);

        public WindowsCloudFilesPlaceholderState GetState(string? relativePath = null)
        {
            string? normalizedPath = null;
            string fullPlaceholderPath = registration.LocalRootPath;
            if (!string.IsNullOrWhiteSpace(relativePath))
            {
                normalizedPath = SyncPath.Normalize(relativePath);
                fullPlaceholderPath = ResolvePath(normalizedPath);
            }

            const string operation = "get-placeholder-state";
            try
            {
                return nativeApi.GetPlaceholderState(fullPlaceholderPath);
            }
            catch (Exception exception)
            {
                operationExecutor.RecordFailure(
                    operation,
                    registration.SyncPairId.ToString(),
                    registration.LocalRootPath,
                    normalizedPath,
                    exception);
                throw;
            }
        }

        public byte[] GetIdentity(string relativePath)
        {
            return nativeApi.GetPlaceholderIdentity(ResolvePath(relativePath));
        }

        public string ResolvePath(string relativePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
            PlaceholderPath placeholderPath = ResolvePlaceholderPath(
                registration.LocalRootPath,
                SyncPath.Normalize(relativePath));
            if (!_checkedDirectories.Contains(placeholderPath.BaseDirectoryPath))
            {
                pathGuard.EnsureNoForeignReparsePointDescendant(
                    registration.LocalRootPath,
                    placeholderPath.BaseDirectoryPath);
                _checkedDirectories.Add(placeholderPath.BaseDirectoryPath);
            }

            return Path.Combine(placeholderPath.BaseDirectoryPath, placeholderPath.RelativeFileName);
        }
    }
}
