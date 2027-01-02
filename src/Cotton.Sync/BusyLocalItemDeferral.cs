// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Cotton.Sync.Local;
using Cotton.Sync.State;
using Microsoft.Extensions.Logging;
using static Cotton.Sync.HeldSyncPaths;

namespace Cotton.Sync
{
    internal static class BusyLocalItemDeferral
    {
        public static void Defer(
            SyncRunResult result,
            SyncRunOptions options,
            ILogger logger,
            string relativePath,
            LocalFileUnavailableException exception)
        {
            logger.LogWarning(exception, "Deferring busy local item {RelativePath}.", relativePath);
            LocalUploadPolicy.ReportUnavailable(result, options, relativePath, exception);
        }

        public static void DeferSubtrees(
            SyncRunContext context,
            ILogger logger,
            string relativePath,
            HashSet<string> held,
            LocalFileUnavailableException exception)
        {
            Defer(context.Result, context.Options, logger, relativePath, exception);
            HoldSubtrees(context, held);
        }

        public static void HoldSubtrees(SyncRunContext context, HashSet<string> held)
        {
            IncludeRelatedMoves(context, held);
            RecordHeld(context.Result, held, context.LocalDirectoriesByPath, static item => item.RelativePath);
            RecordHeld(context.Result, held, context.RemoteDirectoriesByPath, static item => item.RelativePath);
            RecordHeld(context.Result, held, context.DirectoryStateByPath, static item => item.RelativePath);
            RecordHeld(context.Result, held, context.LocalFilesByPath, static item => item.RelativePath);
            RecordHeld(context.Result, held, context.RemoteFilesByPath, static item => item.RelativePath);
            RecordHeld(context.Result, held, context.FileStateByPath, static item => item.RelativePath);
            ExcludeHeld(context, held);
        }

        private static void IncludeRelatedMoves(SyncRunContext context, HashSet<string> held)
        {
            List<(string From, string To)> moves = FindCloudMoves(context).ToList();
            int previousCount;
            do
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                previousCount = held.Count;
                foreach ((string from, string to) in moves)
                {
                    if (IsHeld(from, held) != IsHeld(to, held))
                    {
                        held.Add(from);
                        held.Add(to);
                    }
                }
            }
            while (previousCount != held.Count);
        }

        private static void RecordHeld<T>(
            SyncRunResult result,
            HashSet<string> held,
            Dictionary<string, T> entries,
            Func<T, string> getRelativePath)
        {
            foreach ((string key, T entry) in entries)
            {
                if (IsHeld(key, held))
                {
                    result.RecordDeferredLocalPath(getRelativePath(entry));
                }
            }
        }
    }
}
