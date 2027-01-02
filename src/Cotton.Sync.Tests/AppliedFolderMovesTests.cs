// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

namespace Cotton.Sync.Tests
{
    public class AppliedFolderMovesTests
    {
        [Test]
        public void FindLaterPaths_FolderAndItsParentMovedSeveralTimes_ReturnsEveryLaterPlace()
        {
            AppliedFolderMoves moves = new();
            moves.Record("pair", "Drafts", "Books");
            moves.Record("pair", "Books/2026", "Archive/Old");
            moves.Record("pair", "Books", "Drafts");
            moves.Record("other", "Archive", "Elsewhere");

            Assert.Multiple(() =>
            {
                Assert.That(moves.FindLaterPaths("pair", "drafts/2026"), Is.EquivalentTo(new[] { "Books/2026", "Archive/Old" }).IgnoreCase);
                Assert.That(moves.FindLaterPaths("pair", "Drafts"), Is.EqualTo(new[] { "Books" }));
                Assert.That(moves.FindLaterPaths("pair", "Music"), Is.Empty);
            });
        }
    }
}
