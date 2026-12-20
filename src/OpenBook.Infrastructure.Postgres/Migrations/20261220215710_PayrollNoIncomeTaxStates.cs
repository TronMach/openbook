using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayrollNoIncomeTaxStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "PaidLeaveWagesMinor",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "StateUnemploymentWagesMinor",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "WorkState",
                table: "Paychecks",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CaresExempt",
                table: "Employees",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "JobTitle",
                table: "Employees",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StatePayrollSetups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    RatePercentTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    RateYear = table.Column<int>(type: "integer", nullable: true),
                    AssessmentPercentTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    AccountNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    LargeEmployer = table.Column<bool>(type: "boolean", nullable: false),
                    UnemploymentAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    PaidLeaveAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    CaresAccountId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatePayrollSetups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StatePayrollSetups_Accounts_CaresAccountId",
                        column: x => x.CaresAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StatePayrollSetups_Accounts_PaidLeaveAccountId",
                        column: x => x.PaidLeaveAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StatePayrollSetups_Accounts_UnemploymentAccountId",
                        column: x => x.UnemploymentAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StatePayrollSetups_CaresAccountId",
                table: "StatePayrollSetups",
                column: "CaresAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_StatePayrollSetups_PaidLeaveAccountId",
                table: "StatePayrollSetups",
                column: "PaidLeaveAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_StatePayrollSetups_State",
                table: "StatePayrollSetups",
                column: "State",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StatePayrollSetups_UnemploymentAccountId",
                table: "StatePayrollSetups",
                column: "UnemploymentAccountId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StatePayrollSetups");

            migrationBuilder.DropColumn(
                name: "PaidLeaveWagesMinor",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "StateUnemploymentWagesMinor",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "WorkState",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "CaresExempt",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "JobTitle",
                table: "Employees");
        }
    }
}
