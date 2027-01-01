// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Diagnostics;
using System.Globalization;
using Cotton.Sync.State;

namespace Cotton.Sync.Local
{
    internal static class PreservedLocalCopies
    {
        internal static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);

        private const string DirectoryName = "deleted";
        private const string TimestampFormat = "yyyyMMdd'T'HHmmssfff'Z'";
        private const char NameSeparator = '-';

        public static string CreateRootPath(string rootPath, DateTime preservedAtUtc)
        {
            string name = preservedAtUtc.ToString(TimestampFormat, CultureInfo.InvariantCulture)
                + NameSeparator
                + Guid.NewGuid().ToString("N");
            return Path.Combine(GetDirectoryPath(rootPath), name);
        }

        public static void RemoveExpired(string rootPath, DateTime utcNow, CancellationToken cancellationToken)
        {
            DirectoryInfo directory = new(GetDirectoryPath(rootPath));
            if (!directory.Exists)
            {
                return;
            }

            DateTime oldestKept = utcNow - RetentionPeriod;
            foreach (DirectoryInfo preserved in directory.EnumerateDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryReadPreservedAt(preserved.Name, out DateTime preservedAtUtc) || preservedAtUtc >= oldestKept)
                {
                    continue;
                }

                try
                {
                    preserved.Delete(recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning(
                        "Could not remove expired local copy '{0}': {1}", preserved.FullName, exception.Message);
                }
            }
        }

        private static string GetDirectoryPath(string rootPath)
        {
            return Path.Combine(SyncMetadataDirectory.GetPath(rootPath), DirectoryName);
        }

        private static bool TryReadPreservedAt(string name, out DateTime preservedAtUtc)
        {
            preservedAtUtc = default;
            string[] parts = name.Split(NameSeparator);
            return parts.Length == 2
                && Guid.TryParseExact(parts[1], "N", out _)
                && DateTime.TryParseExact(
                    parts[0],
                    TimestampFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out preservedAtUtc);
        }
    }
}
