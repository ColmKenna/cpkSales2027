using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224132746_AddTerritoryAssignments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Reps",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reps", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "TerritoryAssignments",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RegionId = table.Column<int>(type: "int", nullable: true),
                CountyId = table.Column<int>(type: "int", nullable: true),
                TownId = table.Column<int>(type: "int", nullable: true),
                LocationId = table.Column<int>(type: "int", nullable: true),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                AssignedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                AssignedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                EndedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TerritoryAssignments", x => x.Id);
                table.CheckConstraint("CK_TerritoryAssignments_OnePlace", "(CASE WHEN RegionId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN CountyId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN TownId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN LocationId IS NULL THEN 0 ELSE 1 END) = 1");
                table.ForeignKey(
                    name: "FK_TerritoryAssignments_Counties_CountyId",
                    column: x => x.CountyId,
                    principalTable: "Counties",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TerritoryAssignments_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TerritoryAssignments_Regions_RegionId",
                    column: x => x.RegionId,
                    principalTable: "Regions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TerritoryAssignments_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TerritoryAssignments_Towns_TownId",
                    column: x => x.TownId,
                    principalTable: "Towns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_CountyId",
            table: "TerritoryAssignments",
            column: "CountyId",
            unique: true,
            filter: "CountyId IS NOT NULL AND EndedAtUtc IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_LocationId",
            table: "TerritoryAssignments",
            column: "LocationId",
            unique: true,
            filter: "LocationId IS NOT NULL AND EndedAtUtc IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_RegionId",
            table: "TerritoryAssignments",
            column: "RegionId",
            unique: true,
            filter: "RegionId IS NOT NULL AND EndedAtUtc IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_RepId",
            table: "TerritoryAssignments",
            column: "RepId");

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_TownId",
            table: "TerritoryAssignments",
            column: "TownId",
            unique: true,
            filter: "TownId IS NOT NULL AND EndedAtUtc IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TerritoryAssignments");

        migrationBuilder.DropTable(
            name: "Reps");
    }
}
