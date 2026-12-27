using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ScanStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "VendorId",
                table: "ScanSessions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "BinId",
                table: "ScanSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "ScanSessions",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FromChosen",
                table: "ScanSessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "MadeId",
                table: "ScanSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ToBinId",
                table: "ScanSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ToChosen",
                table: "ScanSessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ToWarehouseId",
                table: "ScanSessions",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Counts and moves have no vendor, which the older table needs. Nothing in the books comes from them.
            migrationBuilder.Sql("""DELETE FROM "ScanEntries" WHERE "SessionId" IN (SELECT "Id" FROM "ScanSessions" WHERE "VendorId" IS NULL);""");
            migrationBuilder.Sql("""DELETE FROM "ScanSessions" WHERE "VendorId" IS NULL;""");

            migrationBuilder.DropColumn(
                name: "BinId",
                table: "ScanSessions");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "ScanSessions");

            migrationBuilder.DropColumn(
                name: "FromChosen",
                table: "ScanSessions");

            migrationBuilder.DropColumn(
                name: "MadeId",
                table: "ScanSessions");

            migrationBuilder.DropColumn(
                name: "ToBinId",
                table: "ScanSessions");

            migrationBuilder.DropColumn(
                name: "ToChosen",
                table: "ScanSessions");

            migrationBuilder.DropColumn(
                name: "ToWarehouseId",
                table: "ScanSessions");

            migrationBuilder.AlterColumn<Guid>(
                name: "VendorId",
                table: "ScanSessions",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
