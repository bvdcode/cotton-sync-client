// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace Cotton.Sync.Desktop.Platform
{
    internal partial class WindowsCloudFilesNativeApi
    {
        internal void NotifyDehydrateCompleted(WindowsCloudFilesDehydrateCompletionNotification notification)
        {
            ArgumentNullException.ThrowIfNull(notification);
            string identityKey = Convert.ToHexString(notification.FileIdentity);
            if (_dehydrateCompletions.TryRemove(identityKey, out TaskCompletionSource<WindowsCloudFilesDehydrateCompletionNotification>? completion))
            {
                completion.TrySetResult(notification);
            }
        }

        private TaskCompletionSource<WindowsCloudFilesDehydrateCompletionNotification> RegisterDehydrateCompletion(
            byte[] fileIdentity)
        {
            TaskCompletionSource<WindowsCloudFilesDehydrateCompletionNotification> completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            string identityKey = Convert.ToHexString(fileIdentity);
            if (!_dehydrateCompletions.TryAdd(identityKey, completion))
            {
                throw new InvalidOperationException("A Cloud Files dehydration completion is already pending for this identity.");
            }

            return completion;
        }

        private void RemoveDehydrateCompletion(byte[] fileIdentity)
        {
            _dehydrateCompletions.TryRemove(Convert.ToHexString(fileIdentity), out _);
        }

        public void HydratePlaceholder(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            int openResult = CfOpenFileWithOplock(
                WindowsNativePath.ToWin32FilePath(filePath),
                CfOpenFileFlags.None,
                out IntPtr protectedHandle);
            ThrowIfFailed(openResult, nameof(CfOpenFileWithOplock));
            try
            {
                int hydrateResult = CfHydratePlaceholder(
                    protectedHandle,
                    0,
                    -1,
                    CfHydrateFlags.None,
                    IntPtr.Zero);
                ThrowIfFailed(hydrateResult, nameof(CfHydratePlaceholder));
            }
            finally
            {
                CfCloseHandle(protectedHandle);
            }

            try
            {
                SetInSyncState(filePath);
            }
            catch (WindowsCloudFilesNativeException exception)
                when (WindowsCloudFilesNativeOperationExecutor.IsSharingViolation(exception))
            {
                System.Diagnostics.Trace.TraceWarning(
                    "Cloud Files hydration completed while the placeholder was locked: {0}", filePath);
            }
        }

        public WindowsCloudFilesConnection ConnectSyncRoot(WindowsCloudFilesConnectionRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            Directory.CreateDirectory(request.LocalRootPath);

            NativeCallbackState callbackState = new(request.CallbackHandler, this);
            int result = CfConnectSyncRoot(
                request.LocalRootPath,
                callbackState.CallbackTable,
                callbackState.Context,
                GetConnectFlags(),
                out long connectionKey);
            if (result < Succeeded)
            {
                callbackState.Dispose();
                ThrowIfFailed(result, nameof(CfConnectSyncRoot));
            }

            return new WindowsCloudFilesConnection(
                request.LocalRootPath,
                new WindowsCloudFilesConnectionKey(connectionKey),
                DisconnectSyncRoot,
                callbackState);
        }

        internal static CfConnectFlags GetConnectFlags()
        {
            return CfConnectFlags.RequireProcessInfo
                | CfConnectFlags.RequireFullFilePath
                | CfConnectFlags.BlockSelfImplicitHydration;
        }

        internal static CfHydrationPolicyPrimary GetDefaultHydrationPolicyPrimary()
        {
            return CfSyncPolicies.CreateDefault().Hydration.Primary;
        }

        public void DisconnectSyncRoot(WindowsCloudFilesConnectionKey connectionKey)
        {
            int result = CfDisconnectSyncRoot(connectionKey.Value);
            ThrowIfFailed(result, nameof(CfDisconnectSyncRoot));
        }

        public void ReportProviderProgress(WindowsCloudFilesProviderProgress progress)
        {
            ArgumentNullException.ThrowIfNull(progress);
            ArgumentOutOfRangeException.ThrowIfNegative(progress.CompletedBytes);
            ArgumentOutOfRangeException.ThrowIfLessThan(progress.TotalBytes, progress.CompletedBytes);
            int result = CfReportProviderProgress(
                progress.ConnectionKey.Value, progress.TransferKey.Value, progress.TotalBytes, progress.CompletedBytes);
            ThrowIfFailed(result, nameof(CfReportProviderProgress));
        }

        public void TransferData(WindowsCloudFilesTransferData transfer)
        {
            ArgumentNullException.ThrowIfNull(transfer);
            if (transfer.Length < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(transfer), "Cloud Files transfer length cannot be negative.");
            }

            if (transfer.CompletionStatus == WindowsCloudFilesTransferData.StatusSuccess
                && transfer.Length > transfer.Buffer.LongLength)
            {
                throw new ArgumentException("Cloud Files transfer buffer is shorter than the requested transfer length.", nameof(transfer));
            }

            PinnedBuffer buffer = PinnedBuffer.Pin(transfer.Buffer);
            try
            {
                CfOperationInfo operationInfo = new()
                {
                    StructSize = (uint)Marshal.SizeOf<CfOperationInfo>(),
                    Type = CfOperationType.TransferData,
                    ConnectionKey = transfer.ConnectionKey.Value,
                    TransferKey = transfer.TransferKey.Value,
                    CorrelationVector = IntPtr.Zero,
                    SyncStatus = IntPtr.Zero,
                    RequestKey = transfer.RequestKey.Value,
                };
                CfOperationTransferDataParameters parameters = new()
                {
                    ParamSize = (uint)Marshal.SizeOf<CfOperationTransferDataParameters>(),
                    Flags = CfOperationTransferDataFlags.None,
                    CompletionStatus = transfer.CompletionStatus,
                    Buffer = transfer.CompletionStatus == WindowsCloudFilesTransferData.StatusSuccess
                        ? buffer.Pointer
                        : IntPtr.Zero,
                    Offset = transfer.Offset,
                    Length = transfer.Length,
                };

                int result = CfExecute(ref operationInfo, ref parameters);
                ThrowIfFailed(result, nameof(CfExecute));
            }
            finally
            {
                buffer.Dispose();
            }
        }

        public void AcknowledgeDehydrate(WindowsCloudFilesAckDehydrateData dehydrate)
        {
            ArgumentNullException.ThrowIfNull(dehydrate);

            PinnedBuffer fileIdentity = PinnedBuffer.Pin(dehydrate.FileIdentity);
            try
            {
                CfOperationInfo operationInfo = new()
                {
                    StructSize = (uint)Marshal.SizeOf<CfOperationInfo>(),
                    Type = CfOperationType.AckDehydrate,
                    ConnectionKey = dehydrate.ConnectionKey.Value,
                    TransferKey = dehydrate.TransferKey.Value,
                    CorrelationVector = IntPtr.Zero,
                    SyncStatus = IntPtr.Zero,
                    RequestKey = dehydrate.RequestKey.Value,
                };
                CfOperationAckDehydrateParameters parameters = new()
                {
                    ParamSize = (uint)Marshal.SizeOf<CfOperationAckDehydrateParameters>(),
                    Flags = CfOperationAckDehydrateFlags.None,
                    CompletionStatus = dehydrate.CompletionStatus,
                    FileIdentity = fileIdentity.Pointer,
                    FileIdentityLength = fileIdentity.Length,
                };

                int result = CfExecuteAckDehydrate(ref operationInfo, ref parameters);
                ThrowIfFailed(result, nameof(CfExecute));
            }
            finally
            {
                fileIdentity.Dispose();
            }
        }

        public void DehydratePlaceholder(string filePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            int openResult = CfOpenFileWithOplock(
                WindowsNativePath.ToWin32FilePath(filePath),
                CfOpenFileFlags.Exclusive,
                out IntPtr protectedHandle);
            ThrowIfFailed(openResult, nameof(CfOpenFileWithOplock));
            try
            {
                int dehydrateResult = CfDehydratePlaceholder(
                    protectedHandle,
                    0,
                    -1,
                    CfDehydrateFlags.None,
                    IntPtr.Zero);
                ThrowIfFailed(dehydrateResult, nameof(CfDehydratePlaceholder));
            }
            finally
            {
                CfCloseHandle(protectedHandle);
            }
        }

        public async Task<bool> DehydratePlaceholderIfContentMatchesAsync(
            string filePath,
            string expectedContentHash,
            Action? contentValidated,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedContentHash);
            int openResult = CfOpenFileWithOplock(
                WindowsNativePath.ToWin32FilePath(filePath),
                CfOpenFileFlags.Exclusive,
                out IntPtr protectedHandle);
            ThrowIfFailed(openResult, nameof(CfOpenFileWithOplock));
            try
            {
                await using FileStream stream = new(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete,
                    IntegrityHashBufferSize,
                    FileOptions.SequentialScan);
                byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                string contentHash = Convert.ToHexStringLower(hash);
                if (!string.Equals(contentHash, expectedContentHash, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                contentValidated?.Invoke();
                int dehydrateResult = CfDehydratePlaceholder(
                    protectedHandle,
                    0,
                    -1,
                    CfDehydrateFlags.None,
                    IntPtr.Zero);
                ThrowIfFailed(dehydrateResult, nameof(CfDehydratePlaceholder));
                return true;
            }
            finally
            {
                CfCloseHandle(protectedHandle);
            }
        }
    }
}
