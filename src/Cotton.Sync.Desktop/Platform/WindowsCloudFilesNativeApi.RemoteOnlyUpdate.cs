// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesNativeApi
    {
        private const int CloudFileNotInSync = unchecked((int)0x80070179);
        private static readonly int StandardIdentityOffset =
            Marshal.OffsetOf<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.FileIdentity)).ToInt32();

        private static int UpdateUnmodifiedRemoteOnlyFile(
            string filePath, WindowsCloudFilesNativePlaceholder placeholder, byte[] expectedIdentity)
        {
            using SafeFileHandle handle = CreateFile(
                WindowsNativePath.ToWin32FilePath(filePath),
                FileDesiredAccess.ReadAttributes | FileDesiredAccess.WriteData | FileDesiredAccess.WriteAttributes,
                FileShareMode.Read,
                IntPtr.Zero,
                FileCreationDisposition.OpenExisting,
                FileFlagsAndAttributes.OpenReparsePoint,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return HResultFromWin32(Marshal.GetLastWin32Error());
            }

            WindowsCloudFilesPlaceholderIdentity previous = WindowsCloudFilesPlaceholderIdentity.Parse(expectedIdentity);
            if (!MatchesRemoteOnlyBaseline(handle, expectedIdentity, previous, CfInSyncState.NotInSync))
            {
                return CloudFileNotInSync;
            }

            IntPtr fileHandle = handle.DangerousGetHandle();
            ThrowIfFailed(CfSetInSyncState(fileHandle, CfInSyncState.InSync, CfSetInSyncFlags.None, IntPtr.Zero),
                nameof(CfSetInSyncState));
            int result = CloudFileNotInSync;
            try
            {
                // Attribute-only opens can still change the timestamp while this handle denies data writers.
                if (MatchesRemoteOnlyBaseline(handle, expectedIdentity, previous, CfInSyncState.InSync))
                {
                    CfFsMetadata update = CfFsMetadata.UpdateRemoteOnlyFile(placeholder.FileSizeBytes, placeholder.UpdatedAtUtc);
                    result = UpdatePlaceholderMetadata(fileHandle, placeholder.FileIdentity, update,
                        CfUpdateFlags.VerifyInSync | CfUpdateFlags.MarkInSync | CfUpdateFlags.AllowPartial);
                }
                return result;
            }
            finally
            {
                if (result < Succeeded)
                {
                    ThrowIfFailed(CfSetInSyncState(fileHandle, CfInSyncState.NotInSync, CfSetInSyncFlags.None, IntPtr.Zero),
                        nameof(CfSetInSyncState));
                }
            }
        }

        private static bool MatchesRemoteOnlyBaseline(
            SafeFileHandle handle, byte[] expectedIdentity, WindowsCloudFilesPlaceholderIdentity previous, CfInSyncState expectedState)
        {
            if (previous.SizeBytes <= 0 || !File.GetAttributes(handle).HasFlag(FileAttributes.Offline)
                || RandomAccess.GetLength(handle) != previous.SizeBytes
                || File.GetLastWriteTimeUtc(handle) != previous.UpdatedAt.ToUniversalTime())
            {
                return false;
            }

            byte[] data = new byte[StandardIdentityOffset + WindowsCloudFilesPlaceholderIdentity.MaximumIdentityLength];
            using PinnedBuffer buffer = PinnedBuffer.Pin(data);
            int result = CfGetPlaceholderInfo(handle.DangerousGetHandle(), CfPlaceholderInfoClass.Standard,
                buffer.Pointer, buffer.Length, out uint used);
            ThrowIfFailed(result, nameof(CfGetPlaceholderInfo));
            if (used < StandardIdentityOffset + expectedIdentity.Length)
            {
                return false;
            }

            CfPlaceholderStandardInfo info = Marshal.PtrToStructure<CfPlaceholderStandardInfo>(buffer.Pointer);
            return info.InSyncState == expectedState
                && info.OnDiskDataSize == 0 && info.ModifiedDataSize == 0
                && info.FileIdentityLength == expectedIdentity.Length
                && data.AsSpan(StandardIdentityOffset, expectedIdentity.Length).SequenceEqual(expectedIdentity);
        }
    }
}
