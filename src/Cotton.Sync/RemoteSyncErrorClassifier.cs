// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Net;
using Cotton.Sdk;

namespace Cotton.Sync
{
    internal static class RemoteSyncErrorClassifier
    {
        private const HttpStatusCode TooEarlyStatusCode = (HttpStatusCode)425;

        public static bool IsPreconditionFailed(HttpRequestException exception)
        {
            return exception.StatusCode == HttpStatusCode.PreconditionFailed;
        }

        public static bool IsConflict(HttpRequestException exception)
        {
            return exception.StatusCode == HttpStatusCode.Conflict;
        }

        public static bool IsMoveRollbackFailure(HttpRequestException exception)
        {
            return exception.StatusCode switch
            {
                HttpStatusCode.Forbidden => true,
                HttpStatusCode.InsufficientStorage => true,
                _ => false,
            };
        }

        public static bool IsTransient(HttpRequestException exception)
        {
            return IsTransientStatusCode(exception.StatusCode);
        }

        public static bool IsTransient(CottonApiException exception)
        {
            return IsTransientStatusCode(exception.StatusCode);
        }

        private static bool IsTransientStatusCode(HttpStatusCode? statusCode)
        {
            return statusCode switch
            {
                null => true,
                HttpStatusCode.RequestTimeout => true,
                TooEarlyStatusCode => true,
                HttpStatusCode.InternalServerError => true,
                HttpStatusCode.Locked => true,
                HttpStatusCode.BadGateway => true,
                HttpStatusCode.ServiceUnavailable => true,
                HttpStatusCode.GatewayTimeout => true,
                HttpStatusCode.TooManyRequests => true,
                HttpStatusCode.InsufficientStorage => true,
                _ => false,
            };
        }
    }
}
