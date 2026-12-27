using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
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
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Lot",
                table: "ScanEntries",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Serial",
                table: "ScanEntries",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Lots",
                table: "PurchaseOrderReceipts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WaitsForBillTenThousandths",
                table: "PurchaseOrderReceipts",
                type: "INTEGER",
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
