// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Globalization;
using Cotton.Sdk;
using Cotton.Sync.App.Runners;
using Cotton.Sync.Desktop.Platform;
using Cotton.Sync.Local;
using Cotton.Sync.VirtualFiles;
using static Cotton.Sync.Desktop.Shell.DesktopActionRequiredMessageClassifier;

namespace Cotton.Sync.Desktop.Shell
{
    internal static partial class DesktopActionRequiredMessageResolver
    {
        internal const string MissingDesktopSyncChangesApiMessage =
            "Cotton Cloud desktop change feed is unavailable. Check the server deployment; Cotton Sync will retry automatically.";

        internal const string TemporaryServerUnavailableMessage =
            "Cotton Cloud is temporarily unavailable. Cotton Sync will retry automatically.";

        private const string HtmlInsteadOfJsonMessage =
            "Cotton API returned a web page instead of JSON. Check the server URL or backend deployment and retry.";

        private const string GenericSyncErrorMessage =
            "One or more sync folders reported an error. Check diagnostics and retry.";

        private const int InsufficientStorageStatusCode = 507;

        private const string DiskFullMessage =
            "This computer does not have enough free disk space for sync. Free space and retry.";

        private const string RemoteQuotaExceededMessage =
            "Remote storage quota exceeded. Free space in Cotton Cloud or choose a smaller sync folder.";

        private const string RemoteUploadTooLargeMessage =
            "Remote upload was rejected because it is larger than the server limit.";

        private const string RemoteUploadRejectedMessage =
            "Remote upload was rejected by Cotton Cloud. Check diagnostics and retry.";

        private const string CottonApiRejectedRequestMessage =
            "Cotton API rejected the request. Check diagnostics and retry.";

        private const string RemoteMassDeleteGuardPrefix =
            "Remote delete blocked by mass-delete guard.";

        private const string ServerLockedMessage =
            "Cotton Cloud reports that the server is locked. Unlock it in the web app; Cotton Sync will retry automatically.";

        private const string LocalPermissionDeniedMessage =
            "Cotton Sync cannot access one of the local files. Grant file permissions and retry sync.";

        private const string LocalFileUnavailableMessage =
            "Cotton Sync cannot read one of the local files yet. Close the app using it or wait for it to finish saving, then retry sync.";

        private const string LocalSyncFolderMissingMessage =
            "Cotton Sync cannot find the local sync folder. Restore or reconnect the folder, then retry sync.";

        private const string LocalSyncStateDatabaseUnavailableMessage =
            "Local sync state database is unavailable. Run diagnostics and restart Cotton Sync.";

        private const string LocalStateDatabaseCorruptMessage =
            "Local Cotton Sync state appears to be corrupt. Export diagnostics, then reset the local app data or choose a fresh data directory and sign in again.";

        private const string CloudFilesSyncRootRegistrationFailedMessage =
            "Windows virtual files could not register this sync folder with File Explorer. Restart Cotton Sync, then export diagnostics if it repeats.";

        private const string CloudFilesSyncRootConnectionFailedMessage =
            "Windows virtual files could not connect this sync folder to File Explorer. Restart Cotton Sync, then export diagnostics if it repeats.";

        public static string FromStatus(DesktopSyncStatusSnapshot status)
        {
            ArgumentNullException.ThrowIfNull(status);
            DesktopSyncPairStatusSnapshot? failedPair = status.SyncPairs
                .OrderBy(static pair => VirtualFileUserFacingCopy.IsCloudFilesIncompleteMessage(pair.LastError))
                .FirstOrDefault(static pair => RequiresUserAction(pair) && !string.IsNullOrWhiteSpace(pair.LastError));
            if (failedPair is not null)
            {
                return Normalize(failedPair.LastError) ?? GenericSyncErrorMessage;
            }

            return status.SyncPairs.Any(static pair => string.Equals(pair.Status, "Error", StringComparison.Ordinal))
                ? GenericSyncErrorMessage
                : string.Empty;
        }

        public static string FromSyncPairStatus(DesktopSyncPairStatusSnapshot pair)
        {
            return RequiresUserAction(pair)
                ? Normalize(pair.LastError) ?? GenericSyncErrorMessage
                : string.Empty;
        }

        internal static bool RequiresUserAction(DesktopSyncPairStatusSnapshot pair)
        {
            return pair.Status == "Error"
                || (pair.Status is "Scanning" or "Syncing" && !string.IsNullOrWhiteSpace(pair.LastError));
        }

        public static string FromSelfTest(DesktopSelfTestSnapshot selfTest)
        {
            ArgumentNullException.ThrowIfNull(selfTest);
            if (selfTest.Passed)
            {
                return string.Empty;
            }

            return Normalize(selfTest.Items.FirstOrDefault(static item => !item.Passed && !item.Skipped)?.Details)
                ?? "Self-test failed.";
        }

        public static string FromException(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            switch (exception)
            {
                case var _ when SyncFailureClassifier.IsSessionRefreshRejected(exception):
                    return "Session expired. Sign in again to continue syncing.";
                case CottonApiException apiException:
                    return NormalizeApiException(apiException)
                        ?? "Cotton API request failed. Check diagnostics and retry.";
                case WindowsCloudFilesNativeException cloudFilesException:
                    return NormalizeCloudFilesNativeOperation(cloudFilesException.Operation)
                        ?? "Windows virtual files hit a Windows Cloud Files error. Restart Cotton Sync, then export diagnostics if it repeats.";
                case LocalFilePermissionDeniedException permissionDeniedException:
                    return CreateLocalPermissionDeniedMessage(permissionDeniedException.RelativePath);
                case LocalFileUnavailableException unavailableException:
                    return CreateLocalFileUnavailableMessage(unavailableException.RelativePath);
                case DirectoryNotFoundException when LooksLikeLocalSyncFolderMissing(exception.Message):
                    return LocalSyncFolderMissingMessage;
                case IOException when LooksLikeDiskFull(exception.Message):
                    return DiskFullMessage;
                default:
                    return Normalize(exception.Message)
                        ?? "Operation could not be completed. Check diagnostics and retry.";
            }
        }

        internal static bool IsMissingDesktopSyncChangesApi(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return false;
            }

            return string.Equals(message, MissingDesktopSyncChangesApiMessage, StringComparison.Ordinal)
                || LooksLikeMissingDesktopSyncChangesApi(message, responseBody: null);
        }

        private static string? NormalizeApiException(CottonApiException exception)
        {
            if (LooksLikeMissingDesktopSyncChangesApi(exception.Message, exception.ResponseBody))
            {
                return MissingDesktopSyncChangesApiMessage;
            }

            if (exception.StatusCode == System.Net.HttpStatusCode.Locked)
            {
                return ServerLockedMessage;
            }

            if (SyncFailureClassifier.IsTransientConnectionFailure(exception))
            {
                return TemporaryServerUnavailableMessage;
            }

            if (IsQuotaExceededStatus(exception.StatusCode))
            {
                return RemoteQuotaExceededMessage;
            }

            if (exception.StatusCode == System.Net.HttpStatusCode.RequestEntityTooLarge)
            {
                return RemoteUploadTooLargeMessage;
            }

            string? responseMessage = ExtractResponseMessage(exception.ResponseBody);
            string? authMessage = NormalizeAuthMessage(responseMessage);
            if (authMessage is not null)
            {
                return authMessage;
            }

            return Normalize(responseMessage)
                ?? Normalize(exception.Message, exception.ResponseBody);
        }

        private static bool IsQuotaExceededStatus(System.Net.HttpStatusCode? statusCode)
        {
            return statusCode.HasValue && (int)statusCode.Value == InsufficientStorageStatusCode;
        }

        private static string? Normalize(string? message, string? responseBody = null)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return null;
            }

            if (message.Contains(VirtualFileUserFacingCopy.CloudFilesMetadataIncompleteMessage, StringComparison.Ordinal)
                || message.Contains(VirtualFileUserFacingCopy.CloudFilesDehydrationIncompleteMessage, StringComparison.Ordinal))
            {
                return message.Trim();
            }

            if (LooksLikeMissingDesktopSyncChangesApi(message, responseBody))
            {
                return MissingDesktopSyncChangesApiMessage;
            }

            if (LooksLikeHtmlInsteadOfJson(message, responseBody))
            {
                return HtmlInsteadOfJsonMessage;
            }

            if (LooksLikeDiskFull(message))
            {
                return DiskFullMessage;
            }

            return NormalizeRemoteMassDeleteGuardMessage(message)
                ?? NormalizeLocalFileMessage(message)
                ?? NormalizeLocalStateMessage(message)
                ?? NormalizeCloudFilesNativeMessage(message)
                ?? NormalizeEmbeddedApiFailureMessage(message)
                ?? message.Trim();
        }

        private static string? NormalizeLocalFileMessage(string message)
        {
            if (LooksLikeLocalPermissionDenied(message))
            {
                return CreateLocalPermissionDeniedMessage(ExtractSingleQuotedPath(message));
            }

            return LooksLikeLocalFileUnavailable(message)
                ? CreateLocalFileUnavailableMessage(ExtractSingleQuotedPath(message))
                : null;
        }

        private static string? NormalizeLocalStateMessage(string message)
        {
            if (LooksLikeLocalSyncFolderMissing(message))
            {
                return LocalSyncFolderMissingMessage;
            }

            if (LooksLikeLocalSyncStateDatabaseUnavailable(message))
            {
                return LocalSyncStateDatabaseUnavailableMessage;
            }

            return LooksLikeLocalStateDatabaseCorrupt(message)
                ? LocalStateDatabaseCorruptMessage
                : null;
        }

        internal static bool TryGetRemoteMassDeleteCount(string? message, out int deleteCount)
        {
            deleteCount = 0;
            if (string.IsNullOrWhiteSpace(message)
                || (!message.Contains(RemoteMassDeleteGuardPrefix, StringComparison.OrdinalIgnoreCase)
                    && !message.Contains("blocked a large remote delete plan", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!TryGetRemoteMassDeleteCountSpan(message, out int start, out int length))
            {
                return false;
            }

            return int.TryParse(
                    message.AsSpan(start, length),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out deleteCount)
                && deleteCount > 0;
        }

        internal static bool TryGetRemoteMassDeleteApproval(
            string? message,
            out RemoteDeletePlanApproval approval)
        {
            const string fingerprintMarker = "Plan fingerprint ";
            approval = null!;
            if (!TryGetRemoteMassDeleteCount(message, out int deleteCount) || message is null)
            {
                return false;
            }

            int markerIndex = message.IndexOf(fingerprintMarker, StringComparison.Ordinal);
            int fingerprintStart = markerIndex + fingerprintMarker.Length;
            const int fingerprintLength = 64;
            int fingerprintEnd = fingerprintStart + fingerprintLength;
            if (markerIndex < 0
                || fingerprintEnd >= message.Length
                || message[fingerprintEnd] != '.')
            {
                return false;
            }

            string fingerprint = message.Substring(fingerprintStart, fingerprintLength);
            if (fingerprint.Any(static character => character is not (>= '0' and <= '9')
                    and not (>= 'a' and <= 'f')))
            {
                return false;
            }

            approval = new RemoteDeletePlanApproval(deleteCount, fingerprint);
            return true;
        }

        private static bool TryGetRemoteMassDeleteCountSpan(
            string message,
            out int start,
            out int length)
        {
            const string marker = "pending deletes exceed limit";
            int markerIndex = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            int end = markerIndex - 1;
            while (end >= 0 && char.IsWhiteSpace(message[end]))
            {
                end--;
            }

            start = end;
            while (start >= 0 && char.IsDigit(message[start]))
            {
                start--;
            }

            length = end - start;
            start++;
            return markerIndex >= 0 && end >= 0 && length > 0;
        }

        private static string? NormalizeRemoteMassDeleteGuardMessage(string message)
        {
            if (!message.Contains(RemoteMassDeleteGuardPrefix, StringComparison.OrdinalIgnoreCase)
                || !message.Contains("pending deletes exceed limit", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string? details = ExtractRemoteMassDeleteGuardDetails(message);
            string detailSuffix = string.IsNullOrWhiteSpace(details)
                ? string.Empty
                : " (" + details + ")";
            return DesktopUserMessageFormatter.Compact(
                "Cotton Sync blocked a large remote delete plan"
                + detailSuffix
                + ". Check local files and Cotton Cloud, then explicitly approve the exact delete plan.");
        }

        private static string? ExtractRemoteMassDeleteGuardDetails(string message)
        {
            int markerIndex = message.IndexOf("pending deletes exceed limit", StringComparison.OrdinalIgnoreCase);
            if (markerIndex < 0)
            {
                return null;
            }

            int detailStart = message.LastIndexOf('.', markerIndex);
            int detailContentStart = detailStart >= 0 ? detailStart + 1 : 0;
            int detailEnd = message.IndexOf('.', markerIndex);
            string details = detailEnd > detailContentStart
                ? message[detailContentStart..detailEnd].Trim()
                : message[detailContentStart..].Trim();
            return details;
        }

        private static string CreateLocalPermissionDeniedMessage(string? relativePath)
        {
            string message = string.IsNullOrWhiteSpace(relativePath)
                ? LocalPermissionDeniedMessage
                : "Cotton Sync cannot access '" + relativePath + "'. Grant file permissions and retry sync.";
            return DesktopUserMessageFormatter.Compact(message);
        }

        private static string CreateLocalFileUnavailableMessage(string? relativePath)
        {
            string message = string.IsNullOrWhiteSpace(relativePath)
                ? LocalFileUnavailableMessage
                : "Cotton Sync cannot read '" + relativePath + "' yet. Close the app using it or wait for it to finish saving, then retry sync.";
            return DesktopUserMessageFormatter.Compact(message);
        }

        private static string? NormalizeAuthMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return null;
            }

            string normalized = message.Trim();
            if (string.Equals(normalized, "Two-factor authentication code is required", StringComparison.OrdinalIgnoreCase))
            {
                return "Enter the 2FA code for this account.";
            }

            if (string.Equals(normalized, "Invalid two-factor authentication code", StringComparison.OrdinalIgnoreCase))
            {
                return "Invalid 2FA code.";
            }

            if (string.Equals(normalized, "Maximum number of TOTP verification attempts exceeded", StringComparison.OrdinalIgnoreCase))
            {
                return "Too many invalid 2FA attempts. Try again later or sign in from the web app.";
            }

            if (string.Equals(normalized, "User not found", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "Invalid password", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "Invalid username or password", StringComparison.OrdinalIgnoreCase))
            {
                return "Invalid username or password.";
            }

            return normalized;
        }

        private static string? NormalizeCloudFilesNativeMessage(string message)
        {
            if (!message.Contains("failed with HRESULT", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return message.Contains("CfRegisterSyncRoot", StringComparison.OrdinalIgnoreCase)
                ? CloudFilesSyncRootRegistrationFailedMessage
                : message.Contains("CfConnectSyncRoot", StringComparison.OrdinalIgnoreCase)
                    ? CloudFilesSyncRootConnectionFailedMessage
                    : message.Contains("CfCreatePlaceholders", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("CfSetPinState", StringComparison.OrdinalIgnoreCase)
                        ? VirtualFileUserFacingCopy.CloudFilesPlaceholderFailedMessage
                        : null;
        }

        private static string? NormalizeCloudFilesNativeOperation(string operation)
        {
            return string.Equals(operation, "CfRegisterSyncRoot", StringComparison.Ordinal)
                ? CloudFilesSyncRootRegistrationFailedMessage
                : string.Equals(operation, "CfConnectSyncRoot", StringComparison.Ordinal)
                    ? CloudFilesSyncRootConnectionFailedMessage
                    : string.Equals(operation, "CfCreatePlaceholders", StringComparison.Ordinal)
                        || string.Equals(operation, "CfSetPinState", StringComparison.Ordinal)
                        ? VirtualFileUserFacingCopy.CloudFilesPlaceholderFailedMessage
                        : null;
        }

        private static string? NormalizeEmbeddedApiFailureMessage(string message)
        {
            if (!message.Contains("Cotton API request", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (LooksLikeCreateFileFromChunksBadRequest(message))
            {
                return RemoteUploadRejectedMessage;
            }

            string? responseMessage = ExtractResponseMessage(ExtractEmbeddedResponseBody(message));
            string? authMessage = NormalizeAuthMessage(responseMessage);
            if (authMessage is not null)
            {
                return authMessage;
            }

            if (IsGenericBadRequestMessage(responseMessage))
            {
                return CottonApiRejectedRequestMessage;
            }

            return responseMessage;
        }
    }
}
