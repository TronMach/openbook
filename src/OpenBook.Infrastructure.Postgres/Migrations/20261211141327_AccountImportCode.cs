using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AccountImportCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImportCode",
                table: "Accounts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Native, not EF's DropColumn: rebuilding Accounts would lose IX_Accounts_SiblingName (raw SQL, not in the model).
            migrationBuilder.Sql("ALTER TABLE \"Accounts\" DROP COLUMN \"ImportCode\";");
        }
    }
}
