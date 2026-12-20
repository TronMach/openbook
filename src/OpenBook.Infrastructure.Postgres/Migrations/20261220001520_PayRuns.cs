using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Paid",
                table: "TimeSheets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "WorkweekStart",
                table: "PayrollSettings",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Monday");

            migrationBuilder.AddColumn<bool>(
                name: "FromTimeSheets",
                table: "Paychecks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "PayRunId",
                table: "Paychecks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PrintedAt",
                table: "Paychecks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeSheetIds",
                table: "Paychecks",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "Employees",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WorkerId",
                table: "Employees",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PayRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Frequency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: false),
                    PeriodEnd = table.Column<DateOnly>(type: "date", nullable: false),
                    PayDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Memo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PayRuns_Accounts_BankAccountId",
                        column: x => x.BankAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Paychecks_PayRunId",
                table: "Paychecks",
                column: "PayRunId");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_WorkerId",
                table: "Employees",
                column: "WorkerId");

            migrationBuilder.CreateIndex(
                name: "IX_PayRuns_BankAccountId",
                table: "PayRuns",
                column: "BankAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayRuns_Frequency_PeriodEnd",
                table: "PayRuns",
                columns: new[] { "Frequency", "PeriodEnd" });

            migrationBuilder.AddForeignKey(
                name: "FK_Employees_Workers_WorkerId",
                table: "Employees",
                column: "WorkerId",
                principalTable: "Workers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Paychecks_PayRuns_PayRunId",
                table: "Paychecks",
                column: "PayRunId",
                principalTable: "PayRuns",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Employees_Workers_WorkerId",
                table: "Employees");

            migrationBuilder.DropForeignKey(
                name: "FK_Paychecks_PayRuns_PayRunId",
                table: "Paychecks");

            migrationBuilder.DropTable(
                name: "PayRuns");

            migrationBuilder.DropIndex(
                name: "IX_Paychecks_PayRunId",
                table: "Paychecks");

            migrationBuilder.DropIndex(
                name: "IX_Employees_WorkerId",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "Paid",
                table: "TimeSheets");

            migrationBuilder.DropColumn(
                name: "WorkweekStart",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "FromTimeSheets",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "PayRunId",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "PrintedAt",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "TimeSheetIds",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "WorkerId",
                table: "Employees");
        }
    }
}
