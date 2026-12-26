using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class BankFewerClicks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BankCsvLayouts",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Shape = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    HasHeader = table.Column<bool>(type: "boolean", nullable: false),
                    DateColumn = table.Column<int>(type: "integer", nullable: false),
                    AmountColumn = table.Column<int>(type: "integer", nullable: true),
                    MoneyOutColumn = table.Column<int>(type: "integer", nullable: true),
                    MoneyInColumn = table.Column<int>(type: "integer", nullable: true),
                    DirectionColumn = table.Column<int>(type: "integer", nullable: true),
                    PayeeColumn = table.Column<int>(type: "integer", nullable: true),
                    ReferenceColumn = table.Column<int>(type: "integer", nullable: true),
                    MemoColumn = table.Column<int>(type: "integer", nullable: true),
                    PositiveIsMoneyOut = table.Column<bool>(type: "boolean", nullable: false),
                    DateOrder = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankCsvLayouts", x => x.AccountId);
                    table.ForeignKey(
                        name: "FK_BankCsvLayouts_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BankCsvLayouts");
        }
    }
}
