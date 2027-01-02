// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Remote;

namespace Cotton.Sync
{
    /// <summary>
    /// Defines options for one synchronization pass.
    /// </summary>
    public class SyncRunOptions
    {
        private const int DefaultMaximumDeletesPerRun = 100;
        private const int DefaultMaximumStoredResultActivities = 1_000;
        private const int DefaultInitialVirtualFilesPopulationQueueCapacity = 2_048;
        private const int DefaultInitialVirtualFilesStateBatchSize = 4_096;
        private const int DefaultInitialVirtualFilesPlaceholderConcurrency = 4;
        private const int DefaultInitialVirtualFilesPlaceholderBatchSize = 64;

        /// <summary>
        /// Gets or sets the filesystem surface reconciled by this pass.
        /// </summary>
        public SyncRunScope Scope { get; set; } = SyncRunScope.Full;

        /// <summary>
        /// Gets or sets current server change evidence for local reconciliation.
        /// </summary>
        public RemoteChangeFeedSnapshot RemoteChanges { get; set; } = RemoteChangeFeedSnapshot.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether remote file deletes bypass trash.
        /// </summary>
        public bool DeleteRemotePermanently { get; set; }

        /// <summary>
        /// Gets or sets how old a local file's last write timestamp must be before upload starts.
        /// Background clients can use this to coalesce write storms and avoid uploading transient intermediate content.
        /// </summary>
        public TimeSpan MinimumLocalUploadAge { get; set; } = TimeSpan.Zero;

        /// <summary>
        /// Gets or sets the maximum number of local files that can be removed in one sync pass.
        /// </summary>
        public int MaximumLocalDeletesPerRun { get; set; } = DefaultMaximumDeletesPerRun;

        /// <summary>
        /// Gets or sets the maximum number of remote delete operations in one sync pass.
        /// A confirmed local folder deletion counts as one operation for its entire subtree.
        /// </summary>
        public int MaximumRemoteDeletesPerRun { get; set; } = DefaultMaximumDeletesPerRun;

        /// <summary>
        /// Gets or sets the exact remote delete plan explicitly approved for this pass.
        /// </summary>
        public RemoteDeletePlanApproval? ApprovedRemoteDeletePlan { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a blocked local deletion plan should restore
        /// the remote files into the local tree instead of deleting them remotely.
        /// </summary>
        public bool RestoreMissingLocalFiles { get; set; }

        /// <summary>
        /// Gets or sets the maximum number of activities retained in the returned result.
        /// Live activity progress is still reported for every activity.
        /// </summary>
        public int MaximumStoredResultActivities { get; set; } = DefaultMaximumStoredResultActivities;

        /// <summary>
        /// Gets or sets the bounded queue size used while initial Windows virtual-files discovery streams placeholders to disk.
        /// </summary>
        public int InitialVirtualFilesPopulationQueueCapacity { get; set; } = DefaultInitialVirtualFilesPopulationQueueCapacity;

        /// <summary>
        /// Gets or sets how many initial Windows virtual-file placeholder state entries are flushed per durable write batch.
        /// </summary>
        public int InitialVirtualFilesStateBatchSize { get; set; } = DefaultInitialVirtualFilesStateBatchSize;

        /// <summary>
        /// Gets or sets how many Windows virtual-file placeholders can be created concurrently during initial population.
        /// </summary>
        public int InitialVirtualFilesPlaceholderConcurrency { get; set; } = DefaultInitialVirtualFilesPlaceholderConcurrency;

        /// <summary>
        /// Gets or sets how many Windows virtual-file placeholders are submitted to a batch-capable writer at once during initial population.
        /// </summary>
        public int InitialVirtualFilesPlaceholderBatchSize { get; set; } = DefaultInitialVirtualFilesPlaceholderBatchSize;

        /// <summary>
        /// Gets or sets a value indicating whether a full Windows virtual-files pass may use the initial or resume streaming fast path.
        /// Disable this when the request is known to require full tree reconciliation.
        /// </summary>
        public bool AllowInitialVirtualFilesStreaming { get; set; } = true;

        /// <summary>
        /// Gets or sets a value indicating whether the streaming fast path compares the complete local tree with
        /// persisted state, so files that were never tracked are uploaded instead of being skipped.
        /// </summary>
        public bool InspectLocalTreeBeforeStreaming { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a full Windows virtual-files recovery pass restores tracked
        /// items that are missing from disk without an observed local deletion.
        /// </summary>
        public bool RestoreUnexpectedlyMissingItems { get; set; }

        /// <summary>
        /// Gets or sets the optional live activity reporter used by UI and CLI clients.
        /// </summary>
        public IProgress<SyncActivity>? ActivityProgress { get; set; }

        /// <summary>
        /// Gets or sets the optional live transfer-progress reporter used by UI clients.
        /// </summary>
        public IProgress<SyncTransferProgress>? TransferProgress { get; set; }

        /// <summary>
        /// Gets or sets the optional aggregate sync-pass progress reporter used by UI clients.
        /// </summary>
        public IProgress<SyncRunProgress>? RunProgress { get; set; }

        /// <summary>
        /// Gets or sets the optional cooperative scheduler yield used after large reconciliation batches.
        /// UI and tray clients can leave this unset; the sync engine will yield to the .NET scheduler.
        /// Tests can inject a deterministic callback to verify batch boundaries without timing sleeps.
        /// </summary>
        public Func<CancellationToken, ValueTask>? CooperativeYieldAsync { get; set; }

        internal SyncRunOptions WithScope(SyncRunScope scope)
        {
            SyncRunOptions options = (SyncRunOptions)MemberwiseClone();
            options.Scope = scope;
            return options;
        }
    }
}
