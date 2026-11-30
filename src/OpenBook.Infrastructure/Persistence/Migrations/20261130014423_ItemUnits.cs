using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ItemUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "SalesReceiptLines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "SalesReceiptLines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "SalesOrderLines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "SalesOrderLines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "InvoiceLines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "InvoiceLines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "EstimateLines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "EstimateLines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "CreditMemoLines",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "CreditMemoLines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ItemUnits",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FactorTenThousandths = table.Column<long>(type: "INTEGER", nullable: false),
                    PriceTenThousandths = table.Column<long>(type: "INTEGER", nullable: true),
                    Barcode = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemUnits", x => new { x.ItemId, x.Name });
                    table.ForeignKey(
                        name: "FK_ItemUnits_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ItemUnits_Barcode",
                table: "ItemUnits",
                column: "Barcode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ItemUnits");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "SalesReceiptLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "SalesReceiptLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "EstimateLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "EstimateLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "CreditMemoLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "CreditMemoLines");
        }
    }
}
