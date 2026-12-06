// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesNativeApi
    {
        public bool ReplaceDirectoryIdentity(string directoryPath, byte[] expectedIdentity, byte[] currentIdentity)
        {
            using SafeFileHandle handle = CreateFile(
                WindowsNativePath.ToWin32FilePath(directoryPath),
                FileDesiredAccess.ReadAttributes | FileDesiredAccess.WriteAttributes | FileDesiredAccess.WriteData,
                FileShareMode.Read,
                IntPtr.Zero,
                FileCreationDisposition.OpenExisting,
                FileFlagsAndAttributes.OpenReparsePoint | FileFlagsAndAttributes.BackupSemantics,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                if (error is 2 or 3)
                {
                    return false;
                }

                throw new WindowsCloudFilesNativeException(nameof(CreateFile), HResultFromWin32(error));
            }

            byte[] actual = ReadPlaceholderIdentity(handle);
            if (actual.AsSpan().SequenceEqual(currentIdentity))
            {
                return true;
            }
            if (!actual.AsSpan().SequenceEqual(expectedIdentity))
            {
                throw new IOException($"Directory identity changed during finalization: {directoryPath}.");
            }

            WritePlaceholderIdentity(handle.DangerousGetHandle(), currentIdentity, CfUpdateFlags.None);
            return true;
        }
    }
}
