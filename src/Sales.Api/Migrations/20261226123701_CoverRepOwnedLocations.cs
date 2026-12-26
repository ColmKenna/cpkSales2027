using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226123701_CoverRepOwnedLocations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_TerritoryAssignments_RepId",
            table: "TerritoryAssignments");

        migrationBuilder.DropIndex(
            name: "IX_Locations_TownId",
            table: "Locations");

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_RepId",
            table: "TerritoryAssignments",
            column: "RepId",
            filter: "EndedAtUtc IS NULL")
            .Annotation("SqlServer:Include", new[] { "RegionId", "CountyId", "TownId", "LocationId" });

        migrationBuilder.CreateIndex(
            name: "IX_Locations_TownId_NormalizedName_Id",
            table: "Locations",
            columns: new[] { "TownId", "NormalizedName", "Id" })
            .Annotation("SqlServer:Include", new[] { "Name", "CustomerId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_TerritoryAssignments_RepId",
            table: "TerritoryAssignments");

        migrationBuilder.DropIndex(
            name: "IX_Locations_TownId_NormalizedName_Id",
            table: "Locations");

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_RepId",
            table: "TerritoryAssignments",
            column: "RepId");

        migrationBuilder.CreateIndex(
            name: "IX_Locations_TownId",
            table: "Locations",
            column: "TownId");
    }
}
