// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using System.Runtime.ExceptionServices;
using Cotton.Sync.State;
using Cotton.Sync.VirtualFiles;

namespace Cotton.Sync
{
    /// <summary>
    /// Contains the activities emitted by one synchronization pass.
    /// </summary>
    public class SyncRunResult
    {
        private string? _actionRequiredMessage;
        private readonly HashSet<string> _deferredLocalPathKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _deferredLocalPaths = [];
        private Exception? _deferredRemoteFailure;
        private readonly HashSet<string> _missingOnlineOnlyPaths = new(StringComparer.OrdinalIgnoreCase);
        private bool _requiresUserAction;
        private int _totalActivityCount;

        /// <summary>
        /// Gets the activities emitted during the pass.
        /// </summary>
        public List<SyncActivity> Activities { get; } = [];

        /// <summary>
        /// Gets the total number of activities emitted during the pass.
        /// </summary>
        public int TotalActivityCount => Math.Max(_totalActivityCount, Activities.Count);

        /// <summary>
        /// Gets a value indicating whether the retained activity list was capped.
        /// </summary>
        public bool IsActivityListTruncated { get; private set; }

        /// <summary>
        /// Gets local paths that were intentionally deferred because they were still changing or too fresh to upload safely.
        /// </summary>
        public IReadOnlyList<string> DeferredLocalPaths => _deferredLocalPaths;

        /// <summary>
        /// Gets a value indicating whether this pass left local changes for a later quiet-window pass.
        /// </summary>
        public bool HasDeferredLocalPaths => _deferredLocalPaths.Count > 0;

        /// <summary>
        /// Gets a value indicating whether the pass stopped on a condition that needs user review.
        /// </summary>
        public bool RequiresUserAction => _requiresUserAction || _missingOnlineOnlyPaths.Count > 0
            || Activities.Any(static activity => activity.RequiresUserAction);

        /// <summary>
        /// Gets the first user-review message, prioritizing issues that require a full review.
        /// </summary>
        public string? ActionRequiredMessage => _actionRequiredMessage
            ?? OtherAction?.Details
            ?? (_missingOnlineOnlyPaths.Count > 0
                ? VirtualFileUserFacingCopy.CreateMissingOnlineOnlyMessage(_missingOnlineOnlyPaths.ToArray())
                : null);

        /// <summary>
        /// Gets the exact retry scope only if it accounts for every outstanding issue.
        /// </summary>
        public IReadOnlyList<string> MissingOnlineOnlyPaths =>
            _requiresUserAction || HasDeferredLocalPaths || OtherAction is not null ? [] : _missingOnlineOnlyPaths.ToArray();

        private SyncActivity? OtherAction => Activities.FirstOrDefault(static activity =>
            activity.RequiresUserAction && !activity.IsMissingOnlineOnlyFile);

        /// <summary>
        /// Records an emitted activity while keeping the retained result history bounded.
        /// </summary>
        public void RecordActivity(SyncActivity activity, int maximumStoredActivities)
        {
            ArgumentNullException.ThrowIfNull(activity);
            ArgumentOutOfRangeException.ThrowIfNegative(maximumStoredActivities);

            _totalActivityCount++;
            if (activity.IsMissingOnlineOnlyFile)
            {
                TrackMissingOnlineOnlyFile(activity.RelativePath);
            }
            else if (activity.RequiresUserAction)
            {
                _requiresUserAction = true;
                _actionRequiredMessage ??= activity.Details;
            }

            if (Activities.Count < maximumStoredActivities)
            {
                Activities.Add(activity);
                return;
            }

            IsActivityListTruncated = true;
        }

        private void TrackMissingOnlineOnlyFile(string relativePath)
        {
            if (_requiresUserAction || !_missingOnlineOnlyPaths.Add(relativePath)
                || _missingOnlineOnlyPaths.Count <= SyncRunScope.MaximumMissingOnlineOnlyPaths)
            {
                return;
            }

            _missingOnlineOnlyPaths.Clear();
            RecordActionRequired(VirtualFileUserFacingCopy.RemoteOnlyLocalChangeRequiresActionMessage);
        }

        /// <summary>
        /// Records a root-level condition that needs user review.
        /// </summary>
        public void RecordActionRequired(string message)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(message);

            _requiresUserAction = true;
            _actionRequiredMessage ??= message.Trim();
        }

        /// <summary>
        /// Records a local path that should be retried after a quiet interval.
        /// </summary>
        public void RecordDeferredLocalPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return;
            }

            string normalized = SyncPath.Normalize(relativePath);
            string key = SyncPath.ToKey(normalized);
            if (_deferredLocalPathKeys.Add(key))
            {
                _deferredLocalPaths.Add(normalized);
            }
        }

        /// <summary>
        /// Records a path whose remote operation failed temporarily while the pass continued with other paths.
        /// </summary>
        public void RecordDeferredRemoteFailure(string relativePath, Exception exception)
        {
            ArgumentNullException.ThrowIfNull(exception);

            RecordDeferredLocalPath(relativePath);
            _deferredRemoteFailure ??= exception;
        }

        /// <summary>
        /// Throws the first temporary remote failure recorded during the pass.
        /// </summary>
        public void ThrowIfRemoteFailureDeferred()
        {
            if (_deferredRemoteFailure is not null)
            {
                ExceptionDispatchInfo.Capture(_deferredRemoteFailure).Throw();
            }
        }

        /// <summary>
        /// Gets whether a local path was deferred during this pass.
        /// </summary>
        public bool IsLocalPathDeferred(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }

            return _deferredLocalPathKeys.Contains(SyncPath.ToKey(relativePath));
        }
    }
}
