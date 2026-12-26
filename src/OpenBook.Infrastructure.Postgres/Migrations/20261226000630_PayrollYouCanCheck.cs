using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayrollYouCanCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ComparedBy",
                table: "PayrollSettings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ComparedOn",
                table: "PayrollSettings",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FutaExempt",
                table: "PayrollSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "SeasonalEmployer",
                table: "PayrollSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "WagesStoppedOn",
                table: "PayrollSettings",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LateDays",
                table: "Paychecks",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PayRegisterImportId",
                table: "Paychecks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PositivePaySentAt",
                table: "Paychecks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PositivePayVoidSentAt",
                table: "Paychecks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NoDailyOvertime",
                table: "Employees",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PayRegisterImports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Choices = table.Column<string>(type: "character varying(60000)", maxLength: 60000, nullable: false),
                    Paychecks = table.Column<int>(type: "integer", nullable: false),
                    FirstPayDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastPayDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ImportedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    UndoneAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayRegisterImports", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Paychecks_PayRegisterImportId",
                table: "Paychecks",
                column: "PayRegisterImportId");

            migrationBuilder.AddForeignKey(
                name: "FK_Paychecks_PayRegisterImports_PayRegisterImportId",
                table: "Paychecks",
                column: "PayRegisterImportId",
                principalTable: "PayRegisterImports",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Paychecks_PayRegisterImports_PayRegisterImportId",
                table: "Paychecks");

            migrationBuilder.DropTable(
                name: "PayRegisterImports");

            migrationBuilder.DropIndex(
                name: "IX_Paychecks_PayRegisterImportId",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "ComparedBy",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "ComparedOn",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "FutaExempt",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "SeasonalEmployer",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "WagesStoppedOn",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "LateDays",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "PayRegisterImportId",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "PositivePaySentAt",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "PositivePayVoidSentAt",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "NoDailyOvertime",
                table: "Employees");
        }
    }
}
