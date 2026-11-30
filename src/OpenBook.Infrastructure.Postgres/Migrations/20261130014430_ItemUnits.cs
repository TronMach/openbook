using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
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
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "SalesReceiptLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "SalesOrderLines",
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "SalesOrderLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "InvoiceLines",
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "InvoiceLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "EstimateLines",
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "EstimateLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "CreditMemoLines",
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "CreditMemoLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ItemUnits",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    FactorTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    PriceTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    Barcode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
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
