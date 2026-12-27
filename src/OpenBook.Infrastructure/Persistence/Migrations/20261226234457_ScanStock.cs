using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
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
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "TEXT");

            migrationBuilder.AddColumn<Guid>(
                name: "BinId",
                table: "ScanSessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "ScanSessions",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FromChosen",
                table: "ScanSessions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "MadeId",
                table: "ScanSessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ToBinId",
                table: "ScanSessions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ToChosen",
                table: "ScanSessions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ToWarehouseId",
                table: "ScanSessions",
                type: "TEXT",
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
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
