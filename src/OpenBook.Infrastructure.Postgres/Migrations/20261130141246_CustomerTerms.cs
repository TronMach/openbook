using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class CustomerTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "VendorCreditLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "SalesReceiptLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "SalesOrderLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "DropShipAddress",
                table: "PurchaseOrders",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DropShipCustomerId",
                table: "PurchaseOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SalesOrderId",
                table: "PurchaseOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MinimumOrderTenThousandths",
                table: "Items",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SellsInWholePacks",
                table: "Items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "InvoiceLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "EstimateLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "CreditMemoLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "BillLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "CustomerItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomerItems_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustomerItems_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_SalesOrderId",
                table: "PurchaseOrders",
                column: "SalesOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerItems_CustomerId_ItemId",
                table: "CustomerItems",
                columns: new[] { "CustomerId", "ItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerItems_ItemId",
                table: "CustomerItems",
                column: "ItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerItems");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_SalesOrderId",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "VendorCreditLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "SalesReceiptLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "DropShipAddress",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "DropShipCustomerId",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "SalesOrderId",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "MinimumOrderTenThousandths",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "SellsInWholePacks",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "EstimateLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "CreditMemoLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "BillLines");
        }
    }
}
