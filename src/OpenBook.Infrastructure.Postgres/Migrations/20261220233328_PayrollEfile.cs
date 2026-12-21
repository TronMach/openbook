using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayrollEfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EfileNameControl",
                table: "PayrollSettings",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EfileSignerName",
                table: "PayrollSettings",
                type: "character varying(35)",
                maxLength: 35,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EfileSignerPhone",
                table: "PayrollSettings",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EfileSignerTitle",
                table: "PayrollSettings",
                type: "character varying(35)",
                maxLength: 35,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EfileSoftwareId",
                table: "PayrollSettings",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EfileNameControl",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "EfileSignerName",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "EfileSignerPhone",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "EfileSignerTitle",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "EfileSoftwareId",
                table: "PayrollSettings");
        }
    }
}
