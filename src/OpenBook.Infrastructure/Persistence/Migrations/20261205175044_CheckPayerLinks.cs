using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CheckPayerLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CheckPayerLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AccountHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AccountLast4 = table.Column<string>(type: "TEXT", maxLength: 4, nullable: true),
                    CustomerId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocumentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ConfirmedBy = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckPayerLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CheckPayerLinks_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CheckPayerLinks_AccountHash_CustomerId",
                table: "CheckPayerLinks",
                columns: new[] { "AccountHash", "CustomerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckPayerLinks_CustomerId",
                table: "CheckPayerLinks",
                column: "CustomerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CheckPayerLinks");
        }
    }
}
