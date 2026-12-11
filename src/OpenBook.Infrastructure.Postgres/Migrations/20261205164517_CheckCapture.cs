using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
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
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AmountInWords",
                table: "CapturedDocuments",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankName",
                table: "CapturedDocuments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Memo",
                table: "CapturedDocuments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayerAccountHash",
                table: "CapturedDocuments",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayerAccountLast4",
                table: "CapturedDocuments",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayerAddress",
                table: "CapturedDocuments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RoutingNumber",
                table: "CapturedDocuments",
                type: "character varying(9)",
                maxLength: 9,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HashKeys",
                columns: table => new
                {
                    Purpose = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProtectedKey = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
