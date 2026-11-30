using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "VendorCreditLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "VendorCreditLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "PurchaseOrderLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "PurchaseOrderLines");

            migrationBuilder.DropColumn(
                name: "UnitFactorTenThousandths",
                table: "BillLines");

            migrationBuilder.DropColumn(
                name: "UnitName",
                table: "BillLines");
        }
    }
}
