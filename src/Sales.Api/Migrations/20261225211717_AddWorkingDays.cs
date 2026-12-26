using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225211717_AddWorkingDays : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Minutes",
            table: "VisitDues",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TravelMinutes",
            table: "Reps",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "WorkingDayMinutes",
            table: "Reps",
            type: "int",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Minutes",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "TravelMinutes",
            table: "Reps");

        migrationBuilder.DropColumn(
            name: "WorkingDayMinutes",
            table: "Reps");
    }
}
