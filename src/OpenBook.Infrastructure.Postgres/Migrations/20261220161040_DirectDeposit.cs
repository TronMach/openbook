using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class DirectDeposit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "NetPayClearingAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AchBatchId",
                table: "Paychecks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CheckThisTime",
                table: "Paychecks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "DepositList",
                table: "Paychecks",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaidBy",
                table: "Paychecks",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Check");

            migrationBuilder.AddColumn<Guid>(
                name: "JournalEntryId",
                table: "AchBatches",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Purpose",
                table: "AchBatches",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Bills");

            migrationBuilder.CreateTable(
                name: "EmployeeBankAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    RoutingNumber = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: false),
                    ProtectedAccountNumber = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    AccountLast4 = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Split = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SplitValueHundredths = table.Column<long>(type: "bigint", nullable: true),
                    PrenoteWanted = table.Column<bool>(type: "boolean", nullable: false),
                    PrenoteBatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    PrenoteDate = table.Column<DateOnly>(type: "date", nullable: true),
                    StoppedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    StopReason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeBankAccounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeBankAccounts_AchBatches_PrenoteBatchId",
                        column: x => x.PrenoteBatchId,
                        principalTable: "AchBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeBankAccounts_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_NetPayClearingAccountId",
                table: "PayrollSettings",
                column: "NetPayClearingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Paychecks_AchBatchId",
                table: "Paychecks",
                column: "AchBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_AchBatches_JournalEntryId",
                table: "AchBatches",
                column: "JournalEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeBankAccounts_EmployeeId",
                table: "EmployeeBankAccounts",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeBankAccounts_PrenoteBatchId",
                table: "EmployeeBankAccounts",
                column: "PrenoteBatchId");

            migrationBuilder.AddForeignKey(
                name: "FK_AchBatches_JournalEntries_JournalEntryId",
                table: "AchBatches",
                column: "JournalEntryId",
                principalTable: "JournalEntries",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Paychecks_AchBatches_AchBatchId",
                table: "Paychecks",
                column: "AchBatchId",
                principalTable: "AchBatches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_NetPayClearingAccountId",
                table: "PayrollSettings",
                column: "NetPayClearingAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AchBatches_JournalEntries_JournalEntryId",
                table: "AchBatches");

            migrationBuilder.DropForeignKey(
                name: "FK_Paychecks_AchBatches_AchBatchId",
                table: "Paychecks");

            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_NetPayClearingAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropTable(
                name: "EmployeeBankAccounts");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_NetPayClearingAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropIndex(
                name: "IX_Paychecks_AchBatchId",
                table: "Paychecks");

            migrationBuilder.DropIndex(
                name: "IX_AchBatches_JournalEntryId",
                table: "AchBatches");

            migrationBuilder.DropColumn(
                name: "NetPayClearingAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "AchBatchId",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "CheckThisTime",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "DepositList",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "PaidBy",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "JournalEntryId",
                table: "AchBatches");

            migrationBuilder.DropColumn(
                name: "Purpose",
                table: "AchBatches");
        }
    }
}
