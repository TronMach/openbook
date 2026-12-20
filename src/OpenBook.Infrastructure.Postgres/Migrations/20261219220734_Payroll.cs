using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class Payroll : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "UsesPayroll",
                table: "Companies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "Employees",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FirstName = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    LastName = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Address = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ProtectedSsn = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SsnLast4 = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    BirthDate = table.Column<DateOnly>(type: "date", nullable: true),
                    HireDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    WorkState = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    PayType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RateTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    Frequency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OvertimeExempt = table.Column<bool>(type: "boolean", nullable: false),
                    DefaultHoursTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    ClassId = table.Column<Guid>(type: "uuid", nullable: true),
                    Memo = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    HasW4 = table.Column<bool>(type: "boolean", nullable: false),
                    W4ReceivedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    W4Version = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FederalStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    W4Step2 = table.Column<bool>(type: "boolean", nullable: false),
                    W4Step3CreditsMinor = table.Column<long>(type: "bigint", nullable: false),
                    W4Step4aOtherIncomeMinor = table.Column<long>(type: "bigint", nullable: false),
                    W4Step4bDeductionsMinor = table.Column<long>(type: "bigint", nullable: false),
                    W4ExtraPerPeriodMinor = table.Column<long>(type: "bigint", nullable: false),
                    W4Allowances = table.Column<int>(type: "integer", nullable: false),
                    FederalExempt = table.Column<bool>(type: "boolean", nullable: false),
                    HasG4 = table.Column<bool>(type: "boolean", nullable: false),
                    G4ReceivedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    GeorgiaStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    GeorgiaDependentAllowances = table.Column<int>(type: "integer", nullable: false),
                    GeorgiaAdditionalAllowances = table.Column<int>(type: "integer", nullable: false),
                    GeorgiaExtraPerPeriodMinor = table.Column<long>(type: "bigint", nullable: false),
                    GeorgiaExempt = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Employees", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Employees_Segments_ClassId",
                        column: x => x.ClassId,
                        principalTable: "Segments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PayrollSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SutaPercentTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    SutaYear = table.Column<int>(type: "integer", nullable: true),
                    WagesAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployerTaxesAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    FederalWithholdingAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    FicaAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    FutaAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    GeorgiaWithholdingAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    GeorgiaSutaAccountId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayrollSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PayrollSettings_Accounts_EmployerTaxesAccountId",
                        column: x => x.EmployerTaxesAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollSettings_Accounts_FederalWithholdingAccountId",
                        column: x => x.FederalWithholdingAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollSettings_Accounts_FicaAccountId",
                        column: x => x.FicaAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollSettings_Accounts_FutaAccountId",
                        column: x => x.FutaAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollSettings_Accounts_GeorgiaSutaAccountId",
                        column: x => x.GeorgiaSutaAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollSettings_Accounts_GeorgiaWithholdingAccountId",
                        column: x => x.GeorgiaWithholdingAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollSettings_Accounts_WagesAccountId",
                        column: x => x.WagesAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Paychecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: false),
                    PeriodEnd = table.Column<DateOnly>(type: "date", nullable: false),
                    PayDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsHistory = table.Column<bool>(type: "boolean", nullable: false),
                    FederalIncomeWagesMinor = table.Column<long>(type: "bigint", nullable: false),
                    SocialSecurityWagesMinor = table.Column<long>(type: "bigint", nullable: false),
                    MedicareWagesMinor = table.Column<long>(type: "bigint", nullable: false),
                    FutaWagesMinor = table.Column<long>(type: "bigint", nullable: false),
                    GeorgiaIncomeWagesMinor = table.Column<long>(type: "bigint", nullable: false),
                    GeorgiaSutaWagesMinor = table.Column<long>(type: "bigint", nullable: false),
                    Steps = table.Column<string>(type: "text", nullable: true),
                    TablesUsed = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Warnings = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    BankAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    CheckNumber = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    Memo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    VoidReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Paychecks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Paychecks_Accounts_BankAccountId",
                        column: x => x.BankAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Paychecks_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Paychecks_JournalEntries_JournalEntryId",
                        column: x => x.JournalEntryId,
                        principalTable: "JournalEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaycheckLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AmountMinor = table.Column<long>(type: "bigint", nullable: false),
                    CalculatedMinor = table.Column<long>(type: "bigint", nullable: true),
                    HoursTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    RateTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    PaycheckId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaycheckLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaycheckLines_Paychecks_PaycheckId",
                        column: x => x.PaycheckId,
                        principalTable: "Paychecks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Employees_ClassId",
                table: "Employees",
                column: "ClassId");

            migrationBuilder.CreateIndex(
                name: "IX_PaycheckLines_PaycheckId",
                table: "PaycheckLines",
                column: "PaycheckId");

            migrationBuilder.CreateIndex(
                name: "IX_Paychecks_BankAccountId",
                table: "Paychecks",
                column: "BankAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Paychecks_EmployeeId_PayDate",
                table: "Paychecks",
                columns: new[] { "EmployeeId", "PayDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Paychecks_JournalEntryId",
                table: "Paychecks",
                column: "JournalEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_Paychecks_Number",
                table: "Paychecks",
                column: "Number");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_EmployerTaxesAccountId",
                table: "PayrollSettings",
                column: "EmployerTaxesAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_FederalWithholdingAccountId",
                table: "PayrollSettings",
                column: "FederalWithholdingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_FicaAccountId",
                table: "PayrollSettings",
                column: "FicaAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_FutaAccountId",
                table: "PayrollSettings",
                column: "FutaAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_GeorgiaSutaAccountId",
                table: "PayrollSettings",
                column: "GeorgiaSutaAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_GeorgiaWithholdingAccountId",
                table: "PayrollSettings",
                column: "GeorgiaWithholdingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_WagesAccountId",
                table: "PayrollSettings",
                column: "WagesAccountId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaycheckLines");

            migrationBuilder.DropTable(
                name: "PayrollSettings");

            migrationBuilder.DropTable(
                name: "Paychecks");

            migrationBuilder.DropTable(
                name: "Employees");

            migrationBuilder.DropColumn(
                name: "UsesPayroll",
                table: "Companies");
        }
    }
}
