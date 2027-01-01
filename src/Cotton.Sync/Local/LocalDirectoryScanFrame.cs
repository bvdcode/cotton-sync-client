// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Local
{
    internal class LocalDirectoryScanFrame : IDisposable
    {
        private readonly EnumerationOptions _enumerationOptions;
        private readonly IEnumerator<string> _directoryEnumerator;
        private IEnumerator<FileInfo>? _fileEnumerator;
        private bool _filesDrained;

        public LocalDirectoryScanFrame(string directoryPath, EnumerationOptions enumerationOptions)
        {
            DirectoryPath = directoryPath;
            _enumerationOptions = enumerationOptions;
            _directoryEnumerator = Directory
                .EnumerateDirectories(directoryPath, "*", _enumerationOptions)
                .GetEnumerator();
        }

        public string DirectoryPath { get; }

        public bool TryReadNextDirectoryPath(out string? directoryPath)
        {
            if (_directoryEnumerator.MoveNext())
            {
                directoryPath = _directoryEnumerator.Current;
                return true;
            }

            directoryPath = null;
            return false;
        }

        public bool TryReadNextFile(out FileInfo? file)
        {
            if (_filesDrained)
            {
                file = null;
                return false;
            }

            _fileEnumerator ??= new DirectoryInfo(DirectoryPath)
                .EnumerateFiles("*", _enumerationOptions)
                .GetEnumerator();
            if (_fileEnumerator.MoveNext())
            {
                file = _fileEnumerator.Current;
                return true;
            }

            _filesDrained = true;
            file = null;
            return false;
        }

        public void Dispose()
        {
            _directoryEnumerator.Dispose();
            _fileEnumerator?.Dispose();
        }
    }
}
