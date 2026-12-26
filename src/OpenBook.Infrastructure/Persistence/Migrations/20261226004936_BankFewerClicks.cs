using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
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
                    AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Shape = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    HasHeader = table.Column<bool>(type: "INTEGER", nullable: false),
                    DateColumn = table.Column<int>(type: "INTEGER", nullable: false),
                    AmountColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    MoneyOutColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    MoneyInColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    DirectionColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    PayeeColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    ReferenceColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    MemoColumn = table.Column<int>(type: "INTEGER", nullable: true),
                    PositiveIsMoneyOut = table.Column<bool>(type: "INTEGER", nullable: false),
                    DateOrder = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true)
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
