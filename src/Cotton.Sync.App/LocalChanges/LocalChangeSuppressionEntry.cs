// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.App.LocalChanges
{
    internal class LocalChangeSuppressionEntry(
        DateTimeOffset expiresAt,
        int remainingEvents,
        LocalChangeSuppressionAvailabilityCondition availabilityCondition,
        bool suppressDeleteEvents,
        bool metadataOnly,
        bool creationOnly,
        long? expectedSizeBytes,
        DateTime? expectedLastWriteUtc)
    {
        public DateTimeOffset ExpiresAt { get; set; } = expiresAt;

        public int RemainingEvents { get; set; } = remainingEvents;

        public LocalChangeSuppressionAvailabilityCondition AvailabilityCondition { get; set; } = availabilityCondition;

        public bool SuppressDeleteEvents { get; set; } = suppressDeleteEvents;

        public bool MetadataOnly { get; set; } = metadataOnly;

        public bool CreationOnly { get; set; } = creationOnly;

        public long? ExpectedSizeBytes { get; set; } = expectedSizeBytes;

        public DateTime? ExpectedLastWriteUtc { get; set; } = expectedLastWriteUtc;
    }
}
