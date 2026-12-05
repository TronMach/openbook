using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DiscountLimitApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Approval",
                table: "SalesOrders",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.AddColumn<string>(
                name: "ApprovalAskedBy",
                table: "SalesOrders",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovalDecidedAt",
                table: "SalesOrders",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalDecidedBy",
                table: "SalesOrders",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalNote",
                table: "SalesOrders",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalReason",
                table: "SalesOrders",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MaxDiscountPercentTenThousandths",
                table: "PermissionSets",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Approval",
                table: "Estimates",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.AddColumn<string>(
                name: "ApprovalAskedBy",
                table: "Estimates",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovalDecidedAt",
                table: "Estimates",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalDecidedBy",
                table: "Estimates",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalNote",
                table: "Estimates",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalReason",
                table: "Estimates",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Approval",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalAskedBy",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalDecidedAt",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalDecidedBy",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalNote",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalReason",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "MaxDiscountPercentTenThousandths",
                table: "PermissionSets");

            migrationBuilder.DropColumn(
                name: "Approval",
                table: "Estimates");

            migrationBuilder.DropColumn(
                name: "ApprovalAskedBy",
                table: "Estimates");

            migrationBuilder.DropColumn(
                name: "ApprovalDecidedAt",
                table: "Estimates");

            migrationBuilder.DropColumn(
                name: "ApprovalDecidedBy",
                table: "Estimates");

            migrationBuilder.DropColumn(
                name: "ApprovalNote",
                table: "Estimates");

            migrationBuilder.DropColumn(
                name: "ApprovalReason",
                table: "Estimates");
        }
    }
}
