// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Globalization;

namespace Cotton.Sync.Desktop.Platform
{
    internal class WindowsCloudFilesNativeException : Exception
    {
        private const int HResultNotUnderSyncRoot = unchecked((int)0x80070186);
        private const int HResultVolumeWithoutSyncRoots = unchecked((int)0x80070001);
        private const int HResultFileNotFound = unchecked((int)0x80070002);
        private const int HResultPathNotFound = unchecked((int)0x80070003);

        public WindowsCloudFilesNativeException(string operation, int hresult)
            : base(CreateMessage(operation, hresult))
        {
            Operation = operation;
            HResult = hresult;
        }

        public string Operation { get; }

        public bool IsMissingPath => HResult is HResultFileNotFound or HResultPathNotFound;

        public static bool IndicatesNoSyncRoot(int hresult) =>
            hresult is HResultNotUnderSyncRoot or HResultVolumeWithoutSyncRoots;

        public static bool IndicatesMissingPath(Exception exception) =>
            exception is WindowsCloudFilesNativeException { IsMissingPath: true }
                or FileNotFoundException or DirectoryNotFoundException;

        private static string CreateMessage(string operation, int hresult)
        {
            return operation + " failed with HRESULT 0x" + hresult.ToString("X8", CultureInfo.InvariantCulture) + ".";
        }
    }
}
