using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225062724_AddPositions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "Latitude",
            table: "Towns",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Longitude",
            table: "Towns",
            type: "float",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "LocationPositions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                LocationId = table.Column<int>(type: "int", nullable: false),
                Latitude = table.Column<double>(type: "float", nullable: false),
                Longitude = table.Column<double>(type: "float", nullable: false),
                AccuracyMetres = table.Column<double>(type: "float", nullable: false),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                CapturedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                RevertedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationPositions", x => x.Id);
                table.ForeignKey(
                    name: "FK_LocationPositions_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LocationPositions_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LocationPositions_LocationId",
            table: "LocationPositions",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_LocationPositions_RepId",
            table: "LocationPositions",
            column: "RepId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LocationPositions");

        migrationBuilder.DropColumn(
            name: "Latitude",
            table: "Towns");

        migrationBuilder.DropColumn(
            name: "Longitude",
            table: "Towns");
    }
}
