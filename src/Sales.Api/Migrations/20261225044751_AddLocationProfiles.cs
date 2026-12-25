using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225044751_AddLocationProfiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LocationProfiles",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                VisitEveryWeeks = table.Column<int>(type: "int", nullable: true),
                VisitMinutes = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationProfiles", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "LocationProfileLinks",
            columns: table => new
            {
                LocationId = table.Column<int>(type: "int", nullable: false),
                ProfileId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationProfileLinks", x => new { x.LocationId, x.ProfileId });
                table.ForeignKey(
                    name: "FK_LocationProfileLinks_LocationProfiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "LocationProfiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LocationProfileLinks_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "LocationProfileThresholds",
            columns: table => new
            {
                ProfileId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Threshold = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                Unit = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationProfileThresholds", x => new { x.ProfileId, x.ProductId });
                table.ForeignKey(
                    name: "FK_LocationProfileThresholds_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_LocationProfileThresholds_LocationProfiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "LocationProfiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LocationProfileLinks_ProfileId",
            table: "LocationProfileLinks",
            column: "ProfileId");

        migrationBuilder.CreateIndex(
            name: "IX_LocationProfiles_NormalizedName",
            table: "LocationProfiles",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_LocationProfileThresholds_ProductId",
            table: "LocationProfileThresholds",
            column: "ProductId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LocationProfileLinks");

        migrationBuilder.DropTable(
            name: "LocationProfileThresholds");

        migrationBuilder.DropTable(
            name: "LocationProfiles");
    }
}
