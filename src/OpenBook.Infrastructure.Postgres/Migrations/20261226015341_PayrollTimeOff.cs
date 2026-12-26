using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayrollTimeOff : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "SickEarnedHoursTenThousandths",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "TimeOffIds",
                table: "Paychecks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "VacationEarnedHoursTenThousandths",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "StateW4OtherAllowances",
                table: "Employees",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "StateW4PercentTenThousandths",
                table: "Employees",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TimeOffEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    HoursTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    LostTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    IsYearTurn = table.Column<bool>(type: "boolean", nullable: false),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TimeOffEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TimeOffEntries_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TimeOffPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Earning = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    HoursWorkedForTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    HoursGivenTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    YearlyMaxTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    CarryoverMaxTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    BalanceMaxTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    WaitingDays = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TimeOffPolicies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TimeOffTaken",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    HoursTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PaycheckId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TimeOffTaken", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TimeOffTaken_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TimeOffTaken_Paychecks_PaycheckId",
                        column: x => x.PaycheckId,
                        principalTable: "Paychecks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "EmployeeTimeOff",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PolicyId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                    OpeningHoursTenThousandths = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeTimeOff", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeTimeOff_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeTimeOff_TimeOffPolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "TimeOffPolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeTimeOff_EmployeeId_Kind",
                table: "EmployeeTimeOff",
                columns: new[] { "EmployeeId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeTimeOff_PolicyId",
                table: "EmployeeTimeOff",
                column: "PolicyId");

            migrationBuilder.CreateIndex(
                name: "IX_TimeOffEntries_EmployeeId",
                table: "TimeOffEntries",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_TimeOffPolicies_Name",
                table: "TimeOffPolicies",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TimeOffTaken_EmployeeId_Date",
                table: "TimeOffTaken",
                columns: new[] { "EmployeeId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_TimeOffTaken_PaycheckId",
                table: "TimeOffTaken",
                column: "PaycheckId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmployeeTimeOff");

            migrationBuilder.DropTable(
                name: "TimeOffEntries");

            migrationBuilder.DropTable(
                name: "TimeOffTaken");

            migrationBuilder.DropTable(
                name: "TimeOffPolicies");

            migrationBuilder.DropColumn(
                name: "SickEarnedHoursTenThousandths",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "TimeOffIds",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "VacationEarnedHoursTenThousandths",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "StateW4OtherAllowances",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "StateW4PercentTenThousandths",
                table: "Employees");
        }
    }
}
