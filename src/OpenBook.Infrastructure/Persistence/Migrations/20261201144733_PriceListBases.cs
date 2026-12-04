using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PriceListBases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BasedOnId",
                table: "PriceLevels",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PriceLevels_BasedOnId",
                table: "PriceLevels",
                column: "BasedOnId");

            migrationBuilder.AddForeignKey(
                name: "FK_PriceLevels_PriceLevels_BasedOnId",
                table: "PriceLevels",
                column: "BasedOnId",
                principalTable: "PriceLevels",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PriceLevels_PriceLevels_BasedOnId",
                table: "PriceLevels");

            migrationBuilder.DropIndex(
                name: "IX_PriceLevels_BasedOnId",
                table: "PriceLevels");

            migrationBuilder.DropColumn(
                name: "BasedOnId",
                table: "PriceLevels");
        }
    }
}
