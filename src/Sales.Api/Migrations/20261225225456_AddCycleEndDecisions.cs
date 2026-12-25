using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225225456_AddCycleEndDecisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "KeptDueBy",
            table: "VisitDues",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MissedReason",
            table: "VisitDues",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "SettledAtUtc",
            table: "VisitDues",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SettledById",
            table: "VisitDues",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "KeptDueBy",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "MissedReason",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "SettledAtUtc",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "SettledById",
            table: "VisitDues");
    }
}
