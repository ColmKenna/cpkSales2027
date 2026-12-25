using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225195119_AddLocationVisitPlans : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LocationVisitPlans",
            columns: table => new
            {
                LocationId = table.Column<int>(type: "int", nullable: false),
                EveryWeeks = table.Column<int>(type: "int", nullable: true),
                Minutes = table.Column<int>(type: "int", nullable: true),
                CycleStart = table.Column<DateOnly>(type: "date", nullable: true),
                ChangedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationVisitPlans", x => x.LocationId);
                table.ForeignKey(
                    name: "FK_LocationVisitPlans_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LocationVisitPlans");
    }
}
