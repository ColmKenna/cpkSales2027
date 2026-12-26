using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226090625_AddLeadProgress : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ClosedAtUtc",
            table: "Leads",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ClosedReason",
            table: "Leads",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "FollowedUpAtUtc",
            table: "Leads",
            type: "datetime2",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ClosedAtUtc",
            table: "Leads");

        migrationBuilder.DropColumn(
            name: "ClosedReason",
            table: "Leads");

        migrationBuilder.DropColumn(
            name: "FollowedUpAtUtc",
            table: "Leads");
    }
}
