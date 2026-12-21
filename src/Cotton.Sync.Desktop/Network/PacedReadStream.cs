// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Desktop.Network
{
    internal class PacedReadStream(
        Stream source,
        TransferPacer pacer,
        HttpContent? owner = null,
        CancellationTokenSource? uploadDeadline = null,
        TimeSpan requestTimeout = default,
        SemaphoreSlim? downloadSlot = null) : Stream
    {
        private SemaphoreSlim? _downloadSlot = downloadSlot;

        internal TimeSpan? LastUploadWrite { get; private set; }

        public override bool CanRead => source.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            TimeSpan started = LastUploadWrite ?? pacer.Elapsed;
            int count = Math.Min(buffer.Length, pacer.ReadSize);
            int read = await source.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                // Only time spent waiting for the local rate budget is exempt from the upload timeout.
                uploadDeadline?.CancelAfter(Timeout.InfiniteTimeSpan);
                await pacer.PaceAsync(started, read, cancellationToken).ConfigureAwait(false);
                pacer.RecordPayload(read);
                if (uploadDeadline is not null)
                {
                    LastUploadWrite = pacer.Elapsed;
                    uploadDeadline.CancelAfter(requestTimeout);
                }
            }

            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Exchange(ref _downloadSlot, null)?.Release();
                owner?.Dispose();
            }

            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
