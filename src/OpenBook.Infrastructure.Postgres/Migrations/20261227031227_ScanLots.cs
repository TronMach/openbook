using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ScanLots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ExpiresOn",
                table: "ScanEntries",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Lot",
                table: "ScanEntries",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Serial",
                table: "ScanEntries",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Lots",
                table: "PurchaseOrderReceipts",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WaitsForBillTenThousandths",
                table: "PurchaseOrderReceipts",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExpiresOn",
                table: "ScanEntries");

            migrationBuilder.DropColumn(
                name: "Lot",
                table: "ScanEntries");

            migrationBuilder.DropColumn(
                name: "Serial",
                table: "ScanEntries");

            migrationBuilder.DropColumn(
                name: "Lots",
                table: "PurchaseOrderReceipts");

            migrationBuilder.DropColumn(
                name: "WaitsForBillTenThousandths",
                table: "PurchaseOrderReceipts");
        }
    }
}
