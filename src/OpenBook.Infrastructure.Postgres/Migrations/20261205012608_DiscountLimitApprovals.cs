using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenBook.Infrastructure.Postgres.Migrations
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
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.AddColumn<string>(
                name: "ApprovalAskedBy",
                table: "SalesOrders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovalDecidedAt",
                table: "SalesOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalDecidedBy",
                table: "SalesOrders",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalNote",
                table: "SalesOrders",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalReason",
                table: "SalesOrders",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MaxDiscountPercentTenThousandths",
                table: "PermissionSets",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Approval",
                table: "Estimates",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotRequired");

            migrationBuilder.AddColumn<string>(
                name: "ApprovalAskedBy",
                table: "Estimates",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovalDecidedAt",
                table: "Estimates",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalDecidedBy",
                table: "Estimates",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalNote",
                table: "Estimates",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovalReason",
                table: "Estimates",
                type: "character varying(2000)",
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
