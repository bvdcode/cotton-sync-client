// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Runtime.InteropServices;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesNativeApi
    {
        internal static void ValidateNativeAbiLayout()
        {
            ValidateOffset<CfCallbackRegistration>(nameof(CfCallbackRegistration.Type), 0);
            ValidateOffset<CfCallbackRegistration>(nameof(CfCallbackRegistration.Callback), 8);
            ValidateSize<CfCallbackRegistration>(16);

            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.StructSize), 0);
            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.ProviderName), 8);
            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.ProviderVersion), 16);
            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.SyncRootIdentity), 24);
            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.SyncRootIdentityLength), 32);
            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.FileIdentity), 40);
            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.FileIdentityLength), 48);
            ValidateOffset<CfSyncRegistration>(nameof(CfSyncRegistration.ProviderId), 52);
            ValidateSize<CfSyncRegistration>(72);

            ValidateOffset<CfSyncPolicies>(nameof(CfSyncPolicies.StructSize), 0);
            ValidateOffset<CfSyncPolicies>(nameof(CfSyncPolicies.Hydration), 4);
            ValidateOffset<CfSyncPolicies>(nameof(CfSyncPolicies.Population), 8);
            ValidateOffset<CfSyncPolicies>(nameof(CfSyncPolicies.InSync), 12);
            ValidateOffset<CfSyncPolicies>(nameof(CfSyncPolicies.HardLink), 16);
            ValidateOffset<CfSyncPolicies>(nameof(CfSyncPolicies.PlaceholderManagement), 20);
            ValidateSize<CfSyncPolicies>(24);

            ValidateOffset<CfPlaceholderCreateInfo>(nameof(CfPlaceholderCreateInfo.RelativeFileName), 0);
            ValidateOffset<CfPlaceholderCreateInfo>(nameof(CfPlaceholderCreateInfo.FsMetadata), 8);
            ValidateOffset<CfPlaceholderCreateInfo>(nameof(CfPlaceholderCreateInfo.FileIdentity), 56);
            ValidateOffset<CfPlaceholderCreateInfo>(nameof(CfPlaceholderCreateInfo.FileIdentityLength), 64);
            ValidateOffset<CfPlaceholderCreateInfo>(nameof(CfPlaceholderCreateInfo.Flags), 68);
            ValidateOffset<CfPlaceholderCreateInfo>(nameof(CfPlaceholderCreateInfo.Result), 72);
            ValidateOffset<CfPlaceholderCreateInfo>(nameof(CfPlaceholderCreateInfo.CreateUsn), 80);
            ValidateSize<CfPlaceholderCreateInfo>(88);

            ValidateOffset<CfFsMetadata>("_basicInfo", 0);
            ValidateOffset<CfFsMetadata>("_fileSize", 40);
            ValidateSize<CfFsMetadata>(48);

            ValidateOffset<FileBasicInfo>(nameof(FileBasicInfo.CreationTime), 0);
            ValidateOffset<FileBasicInfo>(nameof(FileBasicInfo.LastAccessTime), 8);
            ValidateOffset<FileBasicInfo>(nameof(FileBasicInfo.LastWriteTime), 16);
            ValidateOffset<FileBasicInfo>(nameof(FileBasicInfo.ChangeTime), 24);
            ValidateOffset<FileBasicInfo>(nameof(FileBasicInfo.FileAttributes), 32);
            ValidateSize<FileBasicInfo>(40);

            ValidateOffset<CfPlaceholderBasicInfo>(nameof(CfPlaceholderBasicInfo.PinState), 0);
            ValidateOffset<CfPlaceholderBasicInfo>(nameof(CfPlaceholderBasicInfo.InSyncState), 4);
            ValidateOffset<CfPlaceholderBasicInfo>(nameof(CfPlaceholderBasicInfo.FileId), 8);
            ValidateOffset<CfPlaceholderBasicInfo>(nameof(CfPlaceholderBasicInfo.SyncRootFileId), 16);
            ValidateOffset<CfPlaceholderBasicInfo>(nameof(CfPlaceholderBasicInfo.FileIdentityLength), 24);
            ValidateOffset<CfPlaceholderBasicInfo>(nameof(CfPlaceholderBasicInfo.FileIdentity), 28);
            ValidateSize<CfPlaceholderBasicInfo>(32);

            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.OnDiskDataSize), 0);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.ValidatedDataSize), 8);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.ModifiedDataSize), 16);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.PropertiesSize), 24);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.PinState), 32);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.InSyncState), 36);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.FileId), 40);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.SyncRootFileId), 48);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.FileIdentityLength), 56);
            ValidateOffset<CfPlaceholderStandardInfo>(nameof(CfPlaceholderStandardInfo.FileIdentity), 60);
            ValidateSize<CfPlaceholderStandardInfo>(64);

            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.StructSize), 0);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.ConnectionKey), 8);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.CallbackContext), 16);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.VolumeGuidName), 24);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.VolumeDosName), 32);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.VolumeSerialNumber), 40);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.SyncRootFileId), 48);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.SyncRootIdentity), 56);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.SyncRootIdentityLength), 64);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.FileId), 72);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.FileSize), 80);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.FileIdentity), 88);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.FileIdentityLength), 96);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.NormalizedPath), 104);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.TransferKey), 112);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.PriorityHint), 120);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.CorrelationVector), 128);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.ProcessInfo), 136);
            ValidateOffset<CfCallbackInfo>(nameof(CfCallbackInfo.RequestKey), 144);
            ValidateSize<CfCallbackInfo>(152);

            ValidateOffset<CfProcessInfo>(nameof(CfProcessInfo.StructSize), 0);
            ValidateOffset<CfProcessInfo>(nameof(CfProcessInfo.ProcessId), 4);
            ValidateOffset<CfProcessInfo>(nameof(CfProcessInfo.ImagePath), 8);
            ValidateOffset<CfProcessInfo>(nameof(CfProcessInfo.PackageName), 16);
            ValidateOffset<CfProcessInfo>(nameof(CfProcessInfo.ApplicationId), 24);
            ValidateOffset<CfProcessInfo>(nameof(CfProcessInfo.CommandLine), 32);
            ValidateOffset<CfProcessInfo>(nameof(CfProcessInfo.SessionId), 40);
            ValidateSize<CfProcessInfo>(48);

            ValidateOffset<CfOperationInfo>(nameof(CfOperationInfo.StructSize), 0);
            ValidateOffset<CfOperationInfo>(nameof(CfOperationInfo.Type), 4);
            ValidateOffset<CfOperationInfo>(nameof(CfOperationInfo.ConnectionKey), 8);
            ValidateOffset<CfOperationInfo>(nameof(CfOperationInfo.TransferKey), 16);
            ValidateOffset<CfOperationInfo>(nameof(CfOperationInfo.CorrelationVector), 24);
            ValidateOffset<CfOperationInfo>(nameof(CfOperationInfo.SyncStatus), 32);
            ValidateOffset<CfOperationInfo>(nameof(CfOperationInfo.RequestKey), 40);
            ValidateSize<CfOperationInfo>(48);

            ValidateOffset<CfCallbackFetchDataParameters>(nameof(CfCallbackFetchDataParameters.Flags), 8);
            ValidateOffset<CfCallbackFetchDataParameters>(nameof(CfCallbackFetchDataParameters.RequiredFileOffset), 16);
            ValidateOffset<CfCallbackFetchDataParameters>(nameof(CfCallbackFetchDataParameters.RequiredLength), 24);
            ValidateOffset<CfCallbackFetchDataParameters>(nameof(CfCallbackFetchDataParameters.OptionalFileOffset), 32);
            ValidateOffset<CfCallbackFetchDataParameters>(nameof(CfCallbackFetchDataParameters.OptionalLength), 40);
            ValidateOffset<CfCallbackFetchDataParameters>(nameof(CfCallbackFetchDataParameters.LastDehydrationTime), 48);
            ValidateOffset<CfCallbackFetchDataParameters>(nameof(CfCallbackFetchDataParameters.LastDehydrationReason), 56);
            ValidateSize<CfCallbackFetchDataParameters>(64);

            ValidateOffset<CfCallbackCancelFetchDataParameters>(nameof(CfCallbackCancelFetchDataParameters.Flags), 8);
            ValidateOffset<CfCallbackCancelFetchDataParameters>(nameof(CfCallbackCancelFetchDataParameters.FileOffset), 16);
            ValidateOffset<CfCallbackCancelFetchDataParameters>(nameof(CfCallbackCancelFetchDataParameters.Length), 24);
            ValidateSize<CfCallbackCancelFetchDataParameters>(32);

            ValidateOffset<CfCallbackDehydrateParameters>(nameof(CfCallbackDehydrateParameters.Flags), 8);
            ValidateOffset<CfCallbackDehydrateParameters>(nameof(CfCallbackDehydrateParameters.Reason), 12);
            ValidateSize<CfCallbackDehydrateParameters>(16);

            ValidateOffset<CfCallbackDehydrateCompletionParameters>(
                nameof(CfCallbackDehydrateCompletionParameters.Flags),
                8);
            ValidateOffset<CfCallbackDehydrateCompletionParameters>(
                nameof(CfCallbackDehydrateCompletionParameters.Reason),
                12);
            ValidateSize<CfCallbackDehydrateCompletionParameters>(16);

            ValidateOffset<CfOperationTransferDataParameters>(nameof(CfOperationTransferDataParameters.Flags), 8);
            ValidateOffset<CfOperationTransferDataParameters>(nameof(CfOperationTransferDataParameters.CompletionStatus), 12);
            ValidateOffset<CfOperationTransferDataParameters>(nameof(CfOperationTransferDataParameters.Buffer), 16);
            ValidateOffset<CfOperationTransferDataParameters>(nameof(CfOperationTransferDataParameters.Offset), 24);
            ValidateOffset<CfOperationTransferDataParameters>(nameof(CfOperationTransferDataParameters.Length), 32);
            ValidateSize<CfOperationTransferDataParameters>(40);

            ValidateOffset<CfOperationAckDehydrateParameters>(nameof(CfOperationAckDehydrateParameters.Flags), 8);
            ValidateOffset<CfOperationAckDehydrateParameters>(nameof(CfOperationAckDehydrateParameters.CompletionStatus), 12);
            ValidateOffset<CfOperationAckDehydrateParameters>(nameof(CfOperationAckDehydrateParameters.FileIdentity), 16);
            ValidateOffset<CfOperationAckDehydrateParameters>(nameof(CfOperationAckDehydrateParameters.FileIdentityLength), 24);
            ValidateSize<CfOperationAckDehydrateParameters>(32);
        }

        private enum CfCallbackType : uint
        {
            FetchData = 0,
            CancelFetchData = 2,
            NotifyDehydrate = 7,
            NotifyDehydrateCompletion = 8,
            None = 0xffffffff,
        }

        private enum CfOperationType : uint
        {
            TransferData = 0,
            AckDehydrate = 5,
        }

        [Flags]
        private enum CfOperationTransferDataFlags : uint
        {
            None = 0x00000000,
        }

        [Flags]
        private enum CfOperationAckDehydrateFlags : uint
        {
            None = 0x00000000,
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void CfCallback(IntPtr callbackInfo, IntPtr callbackParameters);

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct CfCallbackRegistration
        {
            public CfCallbackRegistration(CfCallbackType type, IntPtr callback)
            {
                Type = type;
                Callback = callback;
            }

            public readonly CfCallbackType Type;

            public readonly IntPtr Callback;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CfCallbackInfo
        {
            public uint StructSize;

            public long ConnectionKey;

            public IntPtr CallbackContext;

            public IntPtr VolumeGuidName;

            public IntPtr VolumeDosName;

            public uint VolumeSerialNumber;

            public long SyncRootFileId;

            public IntPtr SyncRootIdentity;

            public uint SyncRootIdentityLength;

            public long FileId;

            public long FileSize;

            public IntPtr FileIdentity;

            public uint FileIdentityLength;

            public IntPtr NormalizedPath;

            public long TransferKey;

            public byte PriorityHint;

            public IntPtr CorrelationVector;

            public IntPtr ProcessInfo;

            public long RequestKey;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CfProcessInfo
        {
            public uint StructSize;

            public uint ProcessId;

            public IntPtr ImagePath;

            public IntPtr PackageName;

            public IntPtr ApplicationId;

            public IntPtr CommandLine;

            public uint SessionId;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CfCallbackFetchDataParameters
        {
            [FieldOffset(0)]
            public uint ParamSize;

            [FieldOffset(8)]
            public uint Flags;

            [FieldOffset(16)]
            public long RequiredFileOffset;

            [FieldOffset(24)]
            public long RequiredLength;

            [FieldOffset(32)]
            public long OptionalFileOffset;

            [FieldOffset(40)]
            public long OptionalLength;

            [FieldOffset(48)]
            public long LastDehydrationTime;

            [FieldOffset(56)]
            public int LastDehydrationReason;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CfCallbackCancelFetchDataParameters
        {
            [FieldOffset(0)]
            public uint ParamSize;

            [FieldOffset(8)]
            public uint Flags;

            [FieldOffset(16)]
            public long FileOffset;

            [FieldOffset(24)]
            public long Length;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CfCallbackDehydrateParameters
        {
            [FieldOffset(0)]
            public uint ParamSize;

            [FieldOffset(8)]
            public uint Flags;

            [FieldOffset(12)]
            public int Reason;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CfCallbackDehydrateCompletionParameters
        {
            [FieldOffset(0)]
            public uint ParamSize;

            [FieldOffset(8)]
            public uint Flags;

            [FieldOffset(12)]
            public int Reason;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CfOperationInfo
        {
            public uint StructSize;

            public CfOperationType Type;

            public long ConnectionKey;

            public long TransferKey;

            public IntPtr CorrelationVector;

            public IntPtr SyncStatus;

            public long RequestKey;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CfOperationTransferDataParameters
        {
            [FieldOffset(0)]
            public uint ParamSize;

            [FieldOffset(8)]
            public CfOperationTransferDataFlags Flags;

            [FieldOffset(12)]
            public int CompletionStatus;

            [FieldOffset(16)]
            public IntPtr Buffer;

            [FieldOffset(24)]
            public long Offset;

            [FieldOffset(32)]
            public long Length;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CfOperationAckDehydrateParameters
        {
            [FieldOffset(0)]
            public uint ParamSize;

            [FieldOffset(8)]
            public CfOperationAckDehydrateFlags Flags;

            [FieldOffset(12)]
            public int CompletionStatus;

            [FieldOffset(16)]
            public IntPtr FileIdentity;

            [FieldOffset(24)]
            public uint FileIdentityLength;
        }

        private static void ValidateOffset<T>(string fieldName, int expectedOffset)
            where T : struct
        {
            int actualOffset = (int)Marshal.OffsetOf<T>(fieldName);
            if (actualOffset != expectedOffset)
            {
                throw new InvalidOperationException(
                    $"{typeof(T).Name}.{fieldName} has offset {actualOffset}, expected {expectedOffset}.");
            }
        }

        private static void ValidateSize<T>(int expectedSize)
            where T : struct
        {
            int actualSize = Marshal.SizeOf<T>();
            if (actualSize != expectedSize)
            {
                throw new InvalidOperationException(
                    $"{typeof(T).Name} has size {actualSize}, expected {expectedSize}.");
            }
        }
    }
}
