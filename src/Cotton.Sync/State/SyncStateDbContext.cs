// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using EasyExtensions.EntityFrameworkCore.Database;
using Microsoft.EntityFrameworkCore;

namespace Cotton.Sync.State
{
    /// <summary>
    /// Entity Framework context for local synchronization state.
    /// </summary>
    public class SyncStateDbContext(DbContextOptions<SyncStateDbContext> options) : AuditedDbContext(options)
    {
        /// <summary>
        /// Gets persisted synchronization baseline entries.
        /// </summary>
        public DbSet<SyncStateEntity> SyncEntries => Set<SyncStateEntity>();

        /// <summary>
        /// Gets persisted remote change-feed checkpoints.
        /// </summary>
        public DbSet<SyncChangeCursorEntity> SyncChangeCursors => Set<SyncChangeCursorEntity>();
    }
}
