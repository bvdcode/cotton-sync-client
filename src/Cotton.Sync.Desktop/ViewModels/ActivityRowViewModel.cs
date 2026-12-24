// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Material.Icons;

namespace Cotton.Sync.Desktop.ViewModels
{
    /// <summary>
    /// Displays one recent synchronization activity.
    /// </summary>
    internal class ActivityRowViewModel
    {
        public string Time { get; init; } = string.Empty;

        public string Kind { get; init; } = string.Empty;

        public string Path { get; init; } = string.Empty;

        public string Details { get; init; } = string.Empty;

        public string ItemName => System.IO.Path.GetFileName(Path);

        public string Location => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;

        public string ResultText => Presentation.Text;

        public MaterialIconKind ResultIcon => Presentation.Icon;

        private (string Text, MaterialIconKind Icon) Presentation => Kind switch
        {
            nameof(SyncActivityKind.Uploaded) => ("Uploaded to cloud", MaterialIconKind.CloudUploadOutline),
            nameof(SyncActivityKind.Downloaded) => ("Downloaded to device", MaterialIconKind.CloudDownloadOutline),
            nameof(SyncActivityKind.Moved) => ("Moved or renamed", MaterialIconKind.FolderMoveOutline),
            nameof(SyncActivityKind.DeletedLocal) => ("Removed from device", MaterialIconKind.TrashCanOutline),
            nameof(SyncActivityKind.DeletedRemote) => ("Removed from cloud", MaterialIconKind.TrashCanOutline),
            nameof(SyncActivityKind.PlaceholderCreated) => ("Available online", MaterialIconKind.CloudOutline),
            nameof(SyncActivityKind.Conflict) => ("Conflict copy saved", MaterialIconKind.FileMultipleOutline),
            nameof(SyncActivityKind.Skipped) => ("Skipped", MaterialIconKind.AlertCircleOutline),
            _ => throw new InvalidOperationException("Unexpected file activity kind."),
        };

        public bool HasPath => !string.IsNullOrWhiteSpace(Path);

        public string CopyText => string.Join(Environment.NewLine,
            new[] { Time + " " + Kind, Path, Details }.Where(static value => !string.IsNullOrWhiteSpace(value)));
    }
}
