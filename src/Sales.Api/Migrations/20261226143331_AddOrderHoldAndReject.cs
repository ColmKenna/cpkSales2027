using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226143331_AddOrderHoldAndReject : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "HeldAtUtc",
            table: "LocationOrders",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "HeldById",
            table: "LocationOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<string>(
            name: "HoldNote",
            table: "LocationOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "RejectedAtUtc",
            table: "LocationOrders",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RejectedById",
            table: "LocationOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<string>(
            name: "RejectionReason",
            table: "LocationOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_HeldAtUtc",
            table: "LocationOrders",
            column: "HeldAtUtc",
            filter: "HeldAtUtc IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_HeldAtUtc",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "HeldAtUtc",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "HeldById",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "HoldNote",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "RejectedAtUtc",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "RejectedById",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "RejectionReason",
            table: "LocationOrders");
    }
}
