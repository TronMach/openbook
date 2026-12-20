using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayrollYearEnd : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BsoUserId",
                table: "PayrollSettings",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KindOfEmployer",
                table: "PayrollSettings",
                type: "character varying(1)",
                maxLength: 1,
                nullable: false,
                defaultValue: "N");

            migrationBuilder.AddColumn<string>(
                name: "W2ContactEmail",
                table: "PayrollSettings",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "W2ContactName",
                table: "PayrollSettings",
                type: "character varying(27)",
                maxLength: 27,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "W2ContactPhone",
                table: "PayrollSettings",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ElectronicW2ConsentOn",
                table: "Employees",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BsoUserId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "KindOfEmployer",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "W2ContactEmail",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "W2ContactName",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "W2ContactPhone",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "ElectronicW2ConsentOn",
                table: "Employees");
        }
    }
}
