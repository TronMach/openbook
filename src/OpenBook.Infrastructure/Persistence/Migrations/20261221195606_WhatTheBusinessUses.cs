using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WhatTheBusinessUses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // What the business uses (first-look review, 2026-12-21): asked at setup, changed in Company details.
            migrationBuilder.AddColumn<bool>(
                name: "ChargesSalesTax",
                table: "Companies",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "KeepsStock",
                table: "Companies",
                type: "INTEGER",
                nullable: false,
                // Companies made before the question was asked keep the Inventory area.
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChargesSalesTax",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "KeepsStock",
                table: "Companies");
        }
    }
}
