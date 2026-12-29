// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Cotton.Sdk;
using Cotton.Sync.Remote;

namespace Cotton.Sync.App.Runners
{
    /// <summary>
    /// Classifies failures that can resolve when the server or connection recovers.
    /// </summary>
    public static class SyncFailureClassifier
    {
        private const HttpStatusCode OriginWebServerUnavailable = (HttpStatusCode)521;
        private const HttpStatusCode TooEarly = (HttpStatusCode)425;

        /// <summary>
        /// Returns whether a failed sync request should be retained for automatic recovery.
        /// </summary>
        public static bool IsTransientSyncFailure(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            return exception switch
            {
                AggregateException aggregateException when aggregateException.InnerExceptions.Count > 0
                    => aggregateException.InnerExceptions.All(IsTransientSyncFailure),
                RemoteDirectoryListingUnavailableException or RemoteFileVersionChangedException => true,
                _ => IsTransientConnectionFailure(exception),
            };
        }

        /// <summary>
        /// Returns whether the server rejected renewal of the current session credentials.
        /// </summary>
        public static bool IsSessionRefreshRejected(Exception exception)
        {
            return exception switch
            {
                CottonTokenRefreshException { InnerException: CottonApiException response }
                    => IsRejectedRefreshResponse(response),
                AggregateException aggregate when aggregate.InnerExceptions.Count > 0
                    => aggregate.InnerExceptions.All(IsSessionRefreshRejected),
                _ => false,
            };
        }

        private static bool IsRejectedRefreshResponse(CottonApiException response)
        {
            string? expectedCode = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "authentication_policy",
                HttpStatusCode.NotFound => "not_found",
                _ => null,
            };
            if (expectedCode is null || string.IsNullOrWhiteSpace(response.ResponseBody)
                || !response.ResponseBody.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                using JsonDocument problem = JsonDocument.Parse(response.ResponseBody);
                JsonElement root = problem.RootElement;
                return root.ValueKind == JsonValueKind.Object
                    && MatchesString(root, "instance", "/api/v1/auth/refresh")
                    && MatchesString(root, "code", expectedCode)
                    && root.TryGetProperty("status", out JsonElement status)
                    && status.ValueKind == JsonValueKind.Number
                    && status.TryGetInt32(out int httpStatus)
                    && (HttpStatusCode)httpStatus == response.StatusCode;
            }
            catch (JsonException)
            {
                Trace.TraceWarning("Token renewal returned HTTP {0} without a valid problem document.", response.StatusCode);
                return false;
            }
        }

        private static bool MatchesString(JsonElement root, string property, string expected)
        {
            return root.TryGetProperty(property, out JsonElement value)
                && value.ValueKind == JsonValueKind.String
                && value.ValueEquals(expected);
        }

        internal static bool IsTransientRemoteStateFailure(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            return exception switch
            {
                RemoteDirectoryListingUnavailableException or RemoteFileVersionChangedException => true,
                AggregateException aggregateException when aggregateException.InnerExceptions.Count > 0
                    => aggregateException.InnerExceptions.All(IsTransientSyncFailure)
                        && aggregateException.InnerExceptions.Any(IsTransientRemoteStateFailure),
                _ => false,
            };
        }

        /// <summary>
        /// Returns whether a failure should remain in automatic connection recovery.
        /// </summary>
        public static bool IsTransientConnectionFailure(Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            return exception switch
            {
                AggregateException aggregateException when aggregateException.InnerExceptions.Count > 0
                    => aggregateException.InnerExceptions.All(IsTransientConnectionFailure),
                RemoteChangeFeedUnavailableException => true,
                CottonTokenRefreshException
                {
                    InnerException: CottonApiException
                    {
                        StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
                    } response,
                } => !IsRejectedRefreshResponse(response),
                CottonApiException apiException => IsTransientApiFailure(apiException),
                HttpRequestException requestException => IsTransientStatusCode(requestException.StatusCode),
                HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded } => true,
                IOException { InnerException: SocketException } => true,
                TimeoutException => true,
                TaskCanceledException => true,
                _ => false,
            };
        }

        private static bool IsTransientApiFailure(CottonApiException exception)
        {
            return IsTransientStatusCode(exception.StatusCode)
                || (exception.StatusCode == HttpStatusCode.NotFound
                    && string.Equals(
                        exception.ResponseBody?.Trim(),
                        "404 page not found",
                        StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsTransientStatusCode(HttpStatusCode? statusCode)
        {
            return statusCode is null
                or HttpStatusCode.RequestTimeout
                or HttpStatusCode.Locked
                or TooEarly
                or HttpStatusCode.TooManyRequests
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout
                or OriginWebServerUnavailable;
        }
    }
}
