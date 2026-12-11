using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CheckCapture : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "AmountInFiguresMinor",
                table: "CapturedDocuments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AmountInWords",
                table: "CapturedDocuments",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankName",
                table: "CapturedDocuments",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Memo",
                table: "CapturedDocuments",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayerAccountHash",
                table: "CapturedDocuments",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayerAccountLast4",
                table: "CapturedDocuments",
                type: "TEXT",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayerAddress",
                table: "CapturedDocuments",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RoutingNumber",
                table: "CapturedDocuments",
                type: "TEXT",
                maxLength: 9,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HashKeys",
                columns: table => new
                {
                    Purpose = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    ProtectedKey = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HashKeys", x => x.Purpose);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CapturedDocuments_PayerAccountHash",
                table: "CapturedDocuments",
                column: "PayerAccountHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HashKeys");

            migrationBuilder.DropIndex(
                name: "IX_CapturedDocuments_PayerAccountHash",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "AmountInFiguresMinor",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "AmountInWords",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "BankName",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "Memo",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "PayerAccountHash",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "PayerAccountLast4",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "PayerAddress",
                table: "CapturedDocuments");

            migrationBuilder.DropColumn(
                name: "RoutingNumber",
                table: "CapturedDocuments");
        }
    }
}
