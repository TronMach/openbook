using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class TrustedDevices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PasskeyId",
                table: "UserSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovedAt",
                table: "UserPasskeys",
                type: "timestamp with time zone",
                nullable: true);

            // Passkeys made before approvals existed count as approved devices, so nobody is shut out when a rule is chosen.
            migrationBuilder.Sql("UPDATE \"UserPasskeys\" SET \"ApprovedAt\" = \"CreatedAt\";");

            migrationBuilder.AddColumn<string>(
                name: "ApprovedBy",
                table: "UserPasskeys",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeviceRule",
                table: "SignInSettings",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "AnyDevice");

            migrationBuilder.AddColumn<string>(
                name: "TrustedNetworks",
                table: "SignInSettings",
                type: "character varying(2500)",
                maxLength: 2500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_PasskeyId",
                table: "UserSessions",
                column: "PasskeyId");

            migrationBuilder.AddForeignKey(
                name: "FK_UserSessions_UserPasskeys_PasskeyId",
                table: "UserSessions",
                column: "PasskeyId",
                principalTable: "UserPasskeys",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_UserSessions_UserPasskeys_PasskeyId",
                table: "UserSessions");

            migrationBuilder.DropIndex(
                name: "IX_UserSessions_PasskeyId",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "PasskeyId",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "ApprovedAt",
                table: "UserPasskeys");

            migrationBuilder.DropColumn(
                name: "ApprovedBy",
                table: "UserPasskeys");

            migrationBuilder.DropColumn(
                name: "DeviceRule",
                table: "SignInSettings");

            migrationBuilder.DropColumn(
                name: "TrustedNetworks",
                table: "SignInSettings");
        }
    }
}
