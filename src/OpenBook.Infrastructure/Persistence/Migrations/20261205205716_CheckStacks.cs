using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CheckStacks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "BackOnly",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "CropHeight",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CropLeft",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CropTop",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CropWidth",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasBack",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Page",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Position",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RecordedAmountMinor",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StackId",
                table: "CapturedDocuments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StackIndex",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CapturedDocuments_StackId",
                table: "CapturedDocuments",
                column: "StackId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CapturedDocuments_StackId",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "BackOnly",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "CropHeight",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "CropLeft",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "CropTop",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "CropWidth",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "HasBack",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "Page",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "Position",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "RecordedAmountMinor",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "StackId",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "StackIndex",
                table: "CapturedDocuments");
        }
    }
}
