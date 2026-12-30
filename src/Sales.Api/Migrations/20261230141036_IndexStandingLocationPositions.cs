using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261230141036_IndexStandingLocationPositions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_LocationPositions_LocationId_CapturedAtUtc_Id",
            table: "LocationPositions",
            columns: new[] { "LocationId", "CapturedAtUtc", "Id" },
            descending: new[] { false, true, true },
            filter: "RevertedAtUtc IS NULL")
            .Annotation("SqlServer:Include", new[] { "RevertedAtUtc", "RepId", "Latitude", "Longitude", "AccuracyMetres" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationPositions_LocationId_CapturedAtUtc_Id",
            table: "LocationPositions");
    }
}
