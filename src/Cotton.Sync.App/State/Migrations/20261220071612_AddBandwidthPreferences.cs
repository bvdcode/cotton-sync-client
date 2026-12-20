// SPDX-License-Identifier: MIT
// Copyright (c) 2025–2026 Vadim Belov <https://belov.us>

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cotton.Sync.App.State.Migrations
{
    /// <inheritdoc />
    public partial class AddBandwidthPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "bandwidth_mode",
                table: "app_preferences",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "download_limit_mbps",
                table: "app_preferences",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "upload_limit_mbps",
                table: "app_preferences",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "bandwidth_mode",
                table: "app_preferences");

            migrationBuilder.DropColumn(
                name: "download_limit_mbps",
                table: "app_preferences");

            migrationBuilder.DropColumn(
                name: "upload_limit_mbps",
                table: "app_preferences");
        }
    }
}
