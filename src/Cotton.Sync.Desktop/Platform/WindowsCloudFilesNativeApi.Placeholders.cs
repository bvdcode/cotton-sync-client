// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesNativeApi
    {
        public void RegisterSyncRoot(WindowsCloudFilesNativeSyncRootRegistration registration)
        {
            ArgumentNullException.ThrowIfNull(registration);
            Directory.CreateDirectory(registration.LocalRootPath);

            PinnedBuffer syncRootIdentity = PinnedBuffer.Pin(registration.SyncRootIdentity);
            try
            {
                CfSyncRegistration nativeRegistration = new()
                {
                    StructSize = (uint)Marshal.SizeOf<CfSyncRegistration>(),
                    ProviderName = registration.ProviderName,
                    ProviderVersion = registration.ProviderVersion,
                    SyncRootIdentity = syncRootIdentity.Pointer,
                    SyncRootIdentityLength = syncRootIdentity.Length,
                    FileIdentity = IntPtr.Zero,
                    FileIdentityLength = 0,
                    ProviderId = registration.ProviderId,
                };
                CfSyncPolicies policies = CfSyncPolicies.CreateDefault();
                int result = CfRegisterSyncRoot(
                    WindowsNativePath.ToWin32FilePath(registration.LocalRootPath),
                    ref nativeRegistration,
                    ref policies,
                    CfRegisterFlags.Update | CfRegisterFlags.MarkInSyncOnRoot);
                ThrowIfFailed(result, nameof(CfRegisterSyncRoot));
            }
            finally
            {
                syncRootIdentity.Dispose();
            }
        }

        public void UnregisterSyncRoot(string localRootPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(localRootPath);
            int result = CfUnregisterSyncRoot(WindowsNativePath.ToWin32FilePath(localRootPath));
            ThrowIfFailed(result, nameof(CfUnregisterSyncRoot));
        }

        public void CreatePlaceholder(WindowsCloudFilesNativePlaceholder placeholder)
        {
            ArgumentNullException.ThrowIfNull(placeholder);
            CreatePlaceholders([placeholder]);
        }

        public void CreatePlaceholders(IReadOnlyList<WindowsCloudFilesNativePlaceholder> placeholders)
        {
            ArgumentNullException.ThrowIfNull(placeholders);
            foreach (IGrouping<string, WindowsCloudFilesNativePlaceholder> group in placeholders
                .GroupBy(static placeholder => placeholder.BaseDirectoryPath, StringComparer.OrdinalIgnoreCase))
            {
                CreatePlaceholdersInDirectory(group.Key, [.. group]);
            }
        }

        private static void CreatePlaceholdersInDirectory(
            string baseDirectoryPath,
            IReadOnlyList<WindowsCloudFilesNativePlaceholder> placeholders)
        {
            Directory.CreateDirectory(baseDirectoryPath);
            PinnedBuffer[] pinnedIdentities = new PinnedBuffer[placeholders.Count];
            try
            {
                CfPlaceholderCreateInfo[] nativePlaceholders = new CfPlaceholderCreateInfo[placeholders.Count];
                for (int index = 0; index < placeholders.Count; index++)
                {
                    WindowsCloudFilesNativePlaceholder placeholder = placeholders[index];
                    pinnedIdentities[index] = PinnedBuffer.Pin(placeholder.FileIdentity);
                    nativePlaceholders[index] = new CfPlaceholderCreateInfo
                    {
                        RelativeFileName = placeholder.RelativeFileName,
                        FsMetadata = placeholder.IsDirectory
                            ? CfFsMetadata.CreateDirectory(placeholder.CreatedAtUtc, placeholder.UpdatedAtUtc)
                            : CfFsMetadata.CreateFile(
                                placeholder.FileSizeBytes,
                                placeholder.CreatedAtUtc,
                                placeholder.UpdatedAtUtc),
                        FileIdentity = pinnedIdentities[index].Pointer,
                        FileIdentityLength = pinnedIdentities[index].Length,
                        Flags = CreatePlaceholderCreateFlags(placeholder.IsDirectory),
                        Result = Succeeded,
                        CreateUsn = 0,
                    };
                }

                int result = CfCreatePlaceholders(
                    WindowsNativePath.ToWin32FilePath(baseDirectoryPath),
                    nativePlaceholders,
                    (uint)nativePlaceholders.Length,
                    CfCreateFlags.StopOnError,
                    out uint entriesProcessed);
                ThrowIfFailed(result, nameof(CfCreatePlaceholders));

                uint processed = Math.Min(entriesProcessed, (uint)nativePlaceholders.Length);
                for (int index = 0; index < processed; index++)
                {
                    ThrowIfFailed(nativePlaceholders[index].Result, nameof(CfCreatePlaceholders));
                }

                if (entriesProcessed != nativePlaceholders.Length)
                {
                    throw new WindowsCloudFilesNativeException(nameof(CfCreatePlaceholders), unchecked((int)0x80004005));
                }
            }
            finally
            {
                foreach (PinnedBuffer pinnedIdentity in pinnedIdentities)
                {
                    pinnedIdentity.Dispose();
                }
            }
        }

        public void UpdatePlaceholder(WindowsCloudFilesNativePlaceholder placeholder)
        {
            ArgumentNullException.ThrowIfNull(placeholder);
            string filePath = Path.Combine(placeholder.BaseDirectoryPath, placeholder.RelativeFileName);
            if (placeholder.IsDirectory)
            {
                using SafeFileHandle handle = CreateFile(
                    WindowsNativePath.ToWin32FilePath(filePath),
                    FileDesiredAccess.WriteData | FileDesiredAccess.WriteAttributes,
                    FileShareMode.Read | FileShareMode.Write | FileShareMode.Delete,
                    IntPtr.Zero,
                    FileCreationDisposition.OpenExisting,
                    FileFlagsAndAttributes.OpenReparsePoint | FileFlagsAndAttributes.BackupSemantics,
                    IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    throw new WindowsCloudFilesNativeException(
                        nameof(CreateFile), HResultFromWin32(Marshal.GetLastWin32Error()));
                }

                CfFsMetadata directory = CfFsMetadata.CreateDirectory(placeholder.CreatedAtUtc, placeholder.UpdatedAtUtc);
                ThrowIfFailed(UpdatePlaceholderMetadata(handle.DangerousGetHandle(), placeholder.FileIdentity,
                    directory, CreateUpdateFlags(isDirectory: true)), nameof(CfUpdatePlaceholder));
                return;
            }

            int openResult = CfOpenFileWithOplock(
                WindowsNativePath.ToWin32FilePath(filePath),
                CfOpenFileFlags.Exclusive | CfOpenFileFlags.WriteAccess,
                out IntPtr protectedHandle);
            ThrowIfFailed(openResult, nameof(CfOpenFileWithOplock));
            WindowsCloudFilesPlaceholderState existingState = GetPlaceholderState(filePath);
            bool dehydrateAfterUpdate = existingState.HasFlag(WindowsCloudFilesPlaceholderState.InSync)
                && !existingState.HasFlag(WindowsCloudFilesPlaceholderState.Partial);
            TaskCompletionSource<WindowsCloudFilesDehydrateCompletionNotification>? dehydrateCompletion =
                dehydrateAfterUpdate ? RegisterDehydrateCompletion(placeholder.FileIdentity) : null;
            int result;
            try
            {
                CfFsMetadata file = CfFsMetadata.CreateFile(
                    placeholder.FileSizeBytes, placeholder.CreatedAtUtc, placeholder.UpdatedAtUtc);
                result = UpdatePlaceholderMetadata(
                    protectedHandle,
                    placeholder.FileIdentity,
                    file,
                    CreateUpdateFlags(isDirectory: false));
            }
            finally
            {
                CfCloseHandle(protectedHandle);
            }

            if (result == CloudFileNotInSync && placeholder.ExistingFileIdentity is not null)
            {
                result = UpdateUnmodifiedRemoteOnlyFile(filePath, placeholder, placeholder.ExistingFileIdentity);
            }

            try
            {
                ThrowIfFailed(result, nameof(CfUpdatePlaceholder));
                if (dehydrateCompletion is not null)
                {
                    WaitForDehydrateCompletion(filePath, placeholder.FileIdentity, dehydrateCompletion);
                }
            }
            catch
            {
                if (dehydrateCompletion is not null)
                {
                    RemoveDehydrateCompletion(placeholder.FileIdentity);
                }

                throw;
            }
        }

        private void WaitForDehydrateCompletion(
            string filePath,
            byte[] fileIdentity,
            TaskCompletionSource<WindowsCloudFilesDehydrateCompletionNotification> completion)
        {
            if (!completion.Task.Wait(TimeSpan.FromSeconds(5)))
            {
                RemoveDehydrateCompletion(fileIdentity);
                throw new TimeoutException("Windows Cloud Files did not report dehydration completion for " + filePath + ".");
            }

            WaitForDehydratedPlaceholder(filePath);
        }

        private void WaitForDehydratedPlaceholder(string filePath)
        {
            TimeSpan[] retryDelays =
            [
                TimeSpan.FromMilliseconds(25),
                TimeSpan.FromMilliseconds(75),
                TimeSpan.FromMilliseconds(150),
                TimeSpan.FromMilliseconds(300),
                TimeSpan.FromMilliseconds(600),
                TimeSpan.FromMilliseconds(1_000),
            ];
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    WindowsCloudFilesPlaceholderState state = GetPlaceholderState(filePath);
                    if (state.HasFlag(WindowsCloudFilesPlaceholderState.Partial)
                        || state.HasFlag(WindowsCloudFilesPlaceholderState.PartiallyOnDisk))
                    {
                        return;
                    }

                    if (attempt >= retryDelays.Length)
                    {
                        throw new InvalidOperationException(
                            "Windows Cloud Files did not report the placeholder as dehydrated. State: " + state + ".");
                    }
                }
                catch (WindowsCloudFilesNativeException exception)
                    when (exception.IsMissingPath && attempt < retryDelays.Length)
                {
                }

                if (attempt >= retryDelays.Length)
                {
                    throw new InvalidOperationException("Windows Cloud Files did not restore the placeholder path after dehydration.");
                }

                Thread.Sleep(retryDelays[attempt]);
            }
        }

        private static int UpdatePlaceholderMetadata(
            IntPtr handle, byte[] identity, CfFsMetadata metadata, CfUpdateFlags flags)
        {
            using PinnedBuffer fileIdentity = PinnedBuffer.Pin(identity);
            return CfUpdatePlaceholder(
                handle,
                ref metadata,
                fileIdentity.Pointer,
                fileIdentity.Length,
                IntPtr.Zero,
                0,
                flags,
                IntPtr.Zero,
                IntPtr.Zero);
        }
    }
}
