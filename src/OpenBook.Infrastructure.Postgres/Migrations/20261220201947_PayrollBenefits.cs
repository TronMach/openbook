using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class PayrollBenefits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BenefitsExpenseAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "GarnishmentsPayableAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "HealthPayableAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "HsaPayableAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OtherDeductionsPayableAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReportHealthCoverage",
                table: "PayrollSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "RetirementPayableAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TipsOwedAccountId",
                table: "PayrollSettings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "QualifiedOvertimeMinor",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "SocialSecurityTipsMinor",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "UncollectedMedicareMinor",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "UncollectedSocialSecurityMinor",
                table: "Paychecks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "TipOccupationCode",
                table: "Employees",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EmployeeBenefits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ValueTenThousandths = table.Column<long>(type: "bigint", nullable: false),
                    MatchUpToPercentTenThousandths = table.Column<long>(type: "bigint", nullable: true),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StartsOn = table.Column<DateOnly>(type: "date", nullable: true),
                    EndsOn = table.Column<DateOnly>(type: "date", nullable: true),
                    HsaFamily = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeBenefits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeBenefits_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_BenefitsExpenseAccountId",
                table: "PayrollSettings",
                column: "BenefitsExpenseAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_GarnishmentsPayableAccountId",
                table: "PayrollSettings",
                column: "GarnishmentsPayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_HealthPayableAccountId",
                table: "PayrollSettings",
                column: "HealthPayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_HsaPayableAccountId",
                table: "PayrollSettings",
                column: "HsaPayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_OtherDeductionsPayableAccountId",
                table: "PayrollSettings",
                column: "OtherDeductionsPayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_RetirementPayableAccountId",
                table: "PayrollSettings",
                column: "RetirementPayableAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollSettings_TipsOwedAccountId",
                table: "PayrollSettings",
                column: "TipsOwedAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeBenefits_EmployeeId",
                table: "EmployeeBenefits",
                column: "EmployeeId");

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_BenefitsExpenseAccountId",
                table: "PayrollSettings",
                column: "BenefitsExpenseAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_GarnishmentsPayableAccountId",
                table: "PayrollSettings",
                column: "GarnishmentsPayableAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_HealthPayableAccountId",
                table: "PayrollSettings",
                column: "HealthPayableAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_HsaPayableAccountId",
                table: "PayrollSettings",
                column: "HsaPayableAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_OtherDeductionsPayableAccountId",
                table: "PayrollSettings",
                column: "OtherDeductionsPayableAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_RetirementPayableAccountId",
                table: "PayrollSettings",
                column: "RetirementPayableAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PayrollSettings_Accounts_TipsOwedAccountId",
                table: "PayrollSettings",
                column: "TipsOwedAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_BenefitsExpenseAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_GarnishmentsPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_HealthPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_HsaPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_OtherDeductionsPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_RetirementPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropForeignKey(
                name: "FK_PayrollSettings_Accounts_TipsOwedAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropTable(
                name: "EmployeeBenefits");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_BenefitsExpenseAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_GarnishmentsPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_HealthPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_HsaPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_OtherDeductionsPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_RetirementPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropIndex(
                name: "IX_PayrollSettings_TipsOwedAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "BenefitsExpenseAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "GarnishmentsPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "HealthPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "HsaPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "OtherDeductionsPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "ReportHealthCoverage",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "RetirementPayableAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "TipsOwedAccountId",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "QualifiedOvertimeMinor",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "SocialSecurityTipsMinor",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "UncollectedMedicareMinor",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "UncollectedSocialSecurityMinor",
                table: "Paychecks");

            migrationBuilder.DropColumn(
                name: "TipOccupationCode",
                table: "Employees");
        }
    }
}
