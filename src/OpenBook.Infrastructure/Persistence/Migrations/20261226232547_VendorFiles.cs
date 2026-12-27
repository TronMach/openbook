using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Barcode",
                table: "CapturedDocumentLines",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Unit",
                table: "CapturedDocumentLines",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VendorFileLayouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    VendorId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Shape = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    CodeColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    BarcodeColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    DescriptionColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    QuantityColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    UnitColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    CostColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    AmountColumn = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorFileLayouts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VendorFileLayouts_Vendors_VendorId",
                        column: x => x.VendorId,
                        principalTable: "Vendors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorFileLayouts_VendorId",
                table: "VendorFileLayouts",
                column: "VendorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorFileLayouts");

            migrationBuilder.DropColumn(
                name: "Barcode",
                table: "CapturedDocumentLines");

            migrationBuilder.DropColumn(
                name: "Unit",
                table: "CapturedDocumentLines");
        }
    }
}
