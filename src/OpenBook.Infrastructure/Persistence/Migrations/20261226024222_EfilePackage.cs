using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EfilePackage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EfileEfin",
                table: "PayrollSettings",
                type: "TEXT",
                maxLength: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EfileEtin",
                table: "PayrollSettings",
                type: "TEXT",
                maxLength: 5,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EfileSubmissions",
                table: "PayrollSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EfileEfin",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "EfileEtin",
                table: "PayrollSettings");

            migrationBuilder.DropColumn(
                name: "EfileSubmissions",
                table: "PayrollSettings");
        }
    }
}
