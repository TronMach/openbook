using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class WholesaleEdition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "VendorReturnId",
                table: "VendorCredits",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "VendorCreditLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "VendorCreditLines",
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "VendorCreditLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "SalesReceiptLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "SalesOrderLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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
                name: "UnitFactorTenThousandths",
                table: "PurchaseOrderLines",
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "PurchaseOrderLines",
                type: "character varying(20)",
                maxLength: 20,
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

            migrationBuilder.AddColumn<string>(
                name: "ShipVia",
                table: "Invoices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrackingNumber",
                table: "Invoices",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "InvoiceLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "EstimateLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

            migrationBuilder.AddColumn<Guid>(
                name: "ReturnAuthorizationId",
                table: "CreditMemos",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "CreditMemoLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

            migrationBuilder.AddColumn<bool>(
                name: "WriteOff",
                table: "CreditMemoLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ReservesStockForOrders",
                table: "Companies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "DropShip",
                table: "BillLines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "UnitFactorTenThousandths",
                table: "BillLines",
                type: "bigint",
                nullable: false,
                defaultValue: 10000L);

            migrationBuilder.AddColumn<string>(
                name: "UnitName",
                table: "BillLines",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CreditMemoReturnLines",
                columns: table => new
                {
                    LineNumber = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CreditMemoId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuantityTenThousandths = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditMemoReturnLines", x => new { x.CreditMemoId, x.LineNumber });
                    table.ForeignKey(
                        name: "FK_CreditMemoReturnLines_CreditMemos_CreditMemoId",
                        column: x => x.CreditMemoId,
                        principalTable: "CreditMemos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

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

            migrationBuilder.CreateTable(
                name: "ReturnAuthorizations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    CustomerReference = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Memo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    RestockingFeePercentTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    TaxCodeId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TotalMinor = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReturnAuthorizations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizations_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizations_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizations_TaxCodes_TaxCodeId",
                        column: x => x.TaxCodeId,
                        principalTable: "TaxCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizations_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VendorCreditReturnLines",
                columns: table => new
                {
                    LineNumber = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VendorCreditId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuantityTenThousandths = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorCreditReturnLines", x => new { x.VendorCreditId, x.LineNumber });
                    table.ForeignKey(
                        name: "FK_VendorCreditReturnLines_VendorCredits_VendorCreditId",
                        column: x => x.VendorCreditId,
                        principalTable: "VendorCredits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VendorReturns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    VendorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    BillId = table.Column<Guid>(type: "uuid", nullable: true),
                    VendorReference = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Memo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    RestockingFeePercentTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TotalMinor = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorReturns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VendorReturns_Bills_BillId",
                        column: x => x.BillId,
                        principalTable: "Bills",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorReturns_Vendors_VendorId",
                        column: x => x.VendorId,
                        principalTable: "Vendors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorReturns_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReturnAuthorizationLines",
                columns: table => new
                {
                    LineNumber = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ReturnAuthorizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    QuantityTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    RateTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    UnitName = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    UnitFactorTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    IncomeAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClassId = table.Column<Guid>(type: "uuid", nullable: true),
                    Taxable = table.Column<bool>(type: "boolean", nullable: false),
                    ListRateTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    PriceSource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TaxRateId = table.Column<Guid>(type: "uuid", nullable: true),
                    Lots = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Group = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OwnerCustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Person = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DropShip = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReturnAuthorizationLines", x => new { x.ReturnAuthorizationId, x.LineNumber });
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizationLines_Accounts_IncomeAccountId",
                        column: x => x.IncomeAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizationLines_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizationLines_ReturnAuthorizations_ReturnAuthori~",
                        column: x => x.ReturnAuthorizationId,
                        principalTable: "ReturnAuthorizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizationLines_Segments_ClassId",
                        column: x => x.ClassId,
                        principalTable: "Segments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnAuthorizationLines_TaxRates_TaxRateId",
                        column: x => x.TaxRateId,
                        principalTable: "TaxRates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VendorReturnLines",
                columns: table => new
                {
                    LineNumber = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    VendorReturnId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    QuantityTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    CostTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    UnitName = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    UnitFactorTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    DropShip = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorReturnLines", x => new { x.VendorReturnId, x.LineNumber });
                    table.ForeignKey(
                        name: "FK_VendorReturnLines_Items_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorReturnLines_VendorReturns_VendorReturnId",
                        column: x => x.VendorReturnId,
                        principalTable: "VendorReturns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorCredits_VendorReturnId",
                table: "VendorCredits",
                column: "VendorReturnId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_SalesOrderId",
                table: "PurchaseOrders",
                column: "SalesOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_CreditMemos_ReturnAuthorizationId",
                table: "CreditMemos",
                column: "ReturnAuthorizationId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerItems_CustomerId_ItemId",
                table: "CustomerItems",
                columns: new[] { "CustomerId", "ItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerItems_ItemId",
                table: "CustomerItems",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemUnits_Barcode",
                table: "ItemUnits",
                column: "Barcode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizationLines_ClassId",
                table: "ReturnAuthorizationLines",
                column: "ClassId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizationLines_IncomeAccountId",
                table: "ReturnAuthorizationLines",
                column: "IncomeAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizationLines_ItemId",
                table: "ReturnAuthorizationLines",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizationLines_TaxRateId",
                table: "ReturnAuthorizationLines",
                column: "TaxRateId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizations_CustomerId_Date",
                table: "ReturnAuthorizations",
                columns: new[] { "CustomerId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizations_InvoiceId",
                table: "ReturnAuthorizations",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizations_Number",
                table: "ReturnAuthorizations",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizations_TaxCodeId",
                table: "ReturnAuthorizations",
                column: "TaxCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnAuthorizations_WarehouseId",
                table: "ReturnAuthorizations",
                column: "WarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorReturnLines_ItemId",
                table: "VendorReturnLines",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorReturns_BillId",
                table: "VendorReturns",
                column: "BillId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorReturns_Number",
                table: "VendorReturns",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorReturns_VendorId_Date",
                table: "VendorReturns",
                columns: new[] { "VendorId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_VendorReturns_WarehouseId",
                table: "VendorReturns",
                column: "WarehouseId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CreditMemoReturnLines");

            migrationBuilder.DropTable(
                name: "CustomerItems");

            migrationBuilder.DropTable(
                name: "ItemUnits");

            migrationBuilder.DropTable(
                name: "ReturnAuthorizationLines");

            migrationBuilder.DropTable(
                name: "VendorCreditReturnLines");

            migrationBuilder.DropTable(
                name: "VendorReturnLines");

            migrationBuilder.DropTable(
                name: "ReturnAuthorizations");

            migrationBuilder.DropTable(
                name: "VendorReturns");

            migrationBuilder.DropIndex(
                name: "IX_VendorCredits_VendorReturnId",
                table: "VendorCredits");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_SalesOrderId",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_CreditMemos_ReturnAuthorizationId",
                table: "CreditMemos");

            migrationBuilder.DropColumn(
                name: "VendorReturnId",
                table: "VendorCredits");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "VendorCreditLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "VendorCreditLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "VendorCreditLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "SalesReceiptLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "SalesReceiptLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "SalesReceiptLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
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
                name: "UnitFactorTenThousandths",
                table: "PurchaseOrderLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "PurchaseOrderLines");

            migrationBuilder.DropColumn(
                name: "MinimumOrderTenThousandths",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "SellsInWholePacks",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "ShipVia",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "TrackingNumber",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "EstimateLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "EstimateLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "EstimateLines");

            migrationBuilder.DropColumn(
                name: "ReturnAuthorizationId",
                table: "CreditMemos");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "CreditMemoLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "CreditMemoLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "CreditMemoLines");

            migrationBuilder.DropColumn(
                name: "WriteOff",
                table: "CreditMemoLines");

            migrationBuilder.DropColumn(
                name: "ReservesStockForOrders",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "DropShip",
                table: "BillLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "BillLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "BillLines");
        }
    }
}
