using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScanPicking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SalesOrderId",
                table: "ScanSessions",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The older version knows no picks. Nothing in the books comes from them: the invoice stands on its own.
            migrationBuilder.Sql("""DELETE FROM "ScanEntries" WHERE "SessionId" IN (SELECT "Id" FROM "ScanSessions" WHERE "Purpose" = 'Pick');""");
            migrationBuilder.Sql("""DELETE FROM "ScanSessions" WHERE "Purpose" = 'Pick';""");

            migrationBuilder.DropColumn(
                name: "SalesOrderId",
                table: "ScanSessions");
        }
    }
}
