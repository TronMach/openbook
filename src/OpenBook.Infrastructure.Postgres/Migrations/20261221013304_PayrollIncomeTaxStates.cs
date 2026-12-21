using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayrollIncomeTaxStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "WithholdingAccountId",
                table: "StatePayrollSetups",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WithholdingNumber",
                table: "StatePayrollSetups",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WithholdingPayer",
                table: "StatePayrollSetups",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Monthly");

            migrationBuilder.AddColumn<long>(
                name: "StateIncomeWagesMinor",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<bool>(
                name: "HasStateW4",
                table: "Employees",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "StateW4Allowances",
                table: "Employees",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "StateW4Exempt",
                table: "Employees",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "StateW4ExtraPerPeriodMinor",
                table: "Employees",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateOnly>(
                name: "StateW4ReceivedOn",
                table: "Employees",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StateW4Status",
                table: "Employees",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "SingleFiler");

            migrationBuilder.CreateIndex(
                name: "IX_StatePayrollSetups_WithholdingAccountId",
                table: "StatePayrollSetups",
                column: "WithholdingAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_StatePayrollSetups_Accounts_WithholdingAccountId",
                table: "StatePayrollSetups",
                column: "WithholdingAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StatePayrollSetups_Accounts_WithholdingAccountId",
                table: "StatePayrollSetups");

            migrationBuilder.DropIndex(
                name: "IX_StatePayrollSetups_WithholdingAccountId",
                table: "StatePayrollSetups");

            migrationBuilder.DropColumn(
                name: "WithholdingAccountId",
                table: "StatePayrollSetups");

            migrationBuilder.DropColumn(
                name: "WithholdingNumber",
                table: "StatePayrollSetups");

            migrationBuilder.DropColumn(
                name: "WithholdingPayer",
                table: "StatePayrollSetups");

            migrationBuilder.DropColumn(
                name: "StateIncomeWagesMinor",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "HasStateW4",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "StateW4Allowances",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "StateW4Exempt",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "StateW4ExtraPerPeriodMinor",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "StateW4ReceivedOn",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "StateW4Status",
                table: "Employees");
        }
    }
}
