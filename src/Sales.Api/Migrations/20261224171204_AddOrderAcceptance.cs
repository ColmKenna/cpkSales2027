using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224171204_AddOrderAcceptance : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "AcceptedAtUtc",
            table: "LocationOrders",
            type: "datetime2",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_State_SubmittedAtUtc",
            table: "LocationOrders",
            columns: new[] { "State", "SubmittedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_State_SubmittedAtUtc",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "AcceptedAtUtc",
            table: "LocationOrders");
    }
}
