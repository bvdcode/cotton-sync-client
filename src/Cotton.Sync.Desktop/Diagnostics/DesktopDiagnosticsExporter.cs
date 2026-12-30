// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cotton.Sync.App.Runners;
using Cotton.Sync.App.SyncPairs;
using Cotton.Sync.Desktop.Composition;

namespace Cotton.Sync.Desktop.Diagnostics
{
    internal class DesktopDiagnosticsExporter
    {
        private const string DiagnosticsDirectoryName = "diagnostics";
        private const string DiagnosticsJsonEntryName = "diagnostics.json";
        private const string LogEntryPrefix = "logs/";
        private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

        public async Task<string> ExportAsync(
            DesktopAppPaths paths,
            DesktopDiagnosticsBundle bundle,
            CancellationToken cancellationToken = default)
        {
            return await ExportAsync(paths, bundle, DesktopDiagnosticsExportOptions.Public, cancellationToken)
                .ConfigureAwait(false);
        }

        public async Task<string> ExportAsync(
            DesktopAppPaths paths,
            DesktopDiagnosticsBundle bundle,
            DesktopDiagnosticsExportOptions options,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(paths);
            ArgumentNullException.ThrowIfNull(bundle);
            ArgumentNullException.ThrowIfNull(options);
            string diagnosticsDirectory = Path.Combine(paths.DataDirectory, DiagnosticsDirectoryName);
            Directory.CreateDirectory(diagnosticsDirectory);
            string archivePath = Path.Combine(diagnosticsDirectory, CreateArchiveFileName(bundle.CreatedAtUtc, options));

            await using FileStream archiveStream = File.Create(archivePath);
            using ZipArchive archive = new(archiveStream, ZipArchiveMode.Create);
            await WriteJsonEntryAsync(archive, paths, bundle, options, cancellationToken).ConfigureAwait(false);
            await AddLogEntriesAsync(archive, paths, bundle, options, cancellationToken).ConfigureAwait(false);
            return archivePath;
        }

        private static async Task WriteJsonEntryAsync(
            ZipArchive archive,
            DesktopAppPaths paths,
            DesktopDiagnosticsBundle bundle,
            DesktopDiagnosticsExportOptions options,
            CancellationToken cancellationToken)
        {
            ZipArchiveEntry entry = archive.CreateEntry(DiagnosticsJsonEntryName);
            await using Stream entryStream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            DesktopDiagnosticsBundle exportBundle = options.IncludePrivateSupportData
                ? bundle
                : DesktopDiagnosticsPublicSanitizer.SanitizeBundle(paths, bundle);
            string json = JsonSerializer.Serialize(exportBundle, JsonOptions);
            string redactedJson = DesktopSecretRedactor.Redact(json);
            await entryStream.WriteAsync(Encoding.UTF8.GetBytes(redactedJson), cancellationToken).ConfigureAwait(false);
        }

        private static JsonSerializerOptions CreateJsonOptions()
        {
            JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
            {
                WriteIndented = true,
            };
            options.Converters.Add(new JsonStringEnumConverter<SyncPairMode>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<SyncTransferDirection>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<SyncRunProgressStage>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<SyncRunCause>(JsonNamingPolicy.CamelCase));
            return options;
        }

        private static async Task AddLogEntriesAsync(
            ZipArchive archive,
            DesktopAppPaths paths,
            DesktopDiagnosticsBundle bundle,
            DesktopDiagnosticsExportOptions options,
            CancellationToken cancellationToken)
        {
            foreach (string logPath in new[] { paths.LogFilePath, paths.CloudFilesLogFilePath })
            {
                string entryName = Path.GetFileName(logPath);
                await AddFileIfExistsAsync(archive, logPath, entryName, paths, bundle, options, cancellationToken)
                    .ConfigureAwait(false);
                for (int index = 1; index <= DesktopLogRetention.RetainedFileCount; index++)
                {
                    string suffix = "." + index.ToString(CultureInfo.InvariantCulture);
                    await AddFileIfExistsAsync(
                        archive,
                        logPath + suffix,
                        entryName + suffix,
                        paths,
                        bundle,
                        options,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private static async Task AddFileIfExistsAsync(
            ZipArchive archive,
            string sourcePath,
            string entryName,
            DesktopAppPaths paths,
            DesktopDiagnosticsBundle bundle,
            DesktopDiagnosticsExportOptions options,
            CancellationToken cancellationToken)
        {
            if (!File.Exists(sourcePath))
            {
                return;
            }

            ZipArchiveEntry entry = archive.CreateEntry(LogEntryPrefix + entryName);
            await using Stream entryStream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            string logContent;
            await using (FileStream sourceStream = new(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                using StreamReader reader = new(sourceStream, Encoding.UTF8);
                logContent = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }

            string redactedLog = options.IncludePrivateSupportData
                ? DesktopSecretRedactor.Redact(logContent)
                : DesktopDiagnosticsPublicSanitizer.SanitizeText(logContent, paths, bundle);
            await entryStream.WriteAsync(Encoding.UTF8.GetBytes(redactedLog), cancellationToken).ConfigureAwait(false);
        }

        private static string CreateArchiveFileName(
            DateTimeOffset createdAtUtc,
            DesktopDiagnosticsExportOptions options)
        {
            return "cotton-sync-diagnostics"
                + options.FileNameSegment
                + "-"
                + createdAtUtc.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + "-"
                + Guid.NewGuid().ToString("N")[..8]
                + ".zip";
        }
    }
}
