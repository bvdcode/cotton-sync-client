// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesNativeApi
    {
        private const int CloudFileNotInSync = unchecked((int)0x80070179);
        private const uint FsctlReadFileUsnData = 0x000900EB;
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
            long usn = ReadFileUsn(handle);
            if (usn <= 0 || previous.SizeBytes <= 0
                || !File.GetAttributes(handle).HasFlag(FileAttributes.Offline)
                || RandomAccess.GetLength(handle) != previous.SizeBytes
                || File.GetLastWriteTimeUtc(handle) != previous.UpdatedAt.ToUniversalTime()
                || !HasUnmodifiedRemoteOnlyIdentity(handle, expectedIdentity))
            {
                return CloudFileNotInSync;
            }

            CfFsMetadata update = CfFsMetadata.UpdateRemoteOnlyFile(placeholder.FileSizeBytes, placeholder.UpdatedAtUtc);
            return UpdatePlaceholderMetadata(handle.DangerousGetHandle(), placeholder.FileIdentity, update,
                CfUpdateFlags.MarkInSync | CfUpdateFlags.AllowPartial, usn);
        }

        private static bool HasUnmodifiedRemoteOnlyIdentity(SafeFileHandle handle, byte[] expectedIdentity)
        {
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
            return info.InSyncState == CfInSyncState.NotInSync
                && info.OnDiskDataSize == 0 && info.ModifiedDataSize == 0
                && info.FileIdentityLength == expectedIdentity.Length
                && data.AsSpan(StandardIdentityOffset, expectedIdentity.Length).SequenceEqual(expectedIdentity);
        }

        private static long ReadFileUsn(SafeFileHandle handle)
        {
            const int usnV2Offset = 24;
            const int majorVersionOffset = 4;
            byte[] record = new byte[1024];
            if (!DeviceIoControl(handle, FsctlReadFileUsnData, IntPtr.Zero, 0,
                    record, (uint)record.Length, out uint used, IntPtr.Zero)
                || used < usnV2Offset + sizeof(long)
                || BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(majorVersionOffset)) != 2)
            {
                return 0;
            }

            return BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(usnV2Offset));
        }
    }
}
