using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224175448_AddScheduledPrices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_BasePrices_CatalogItemId",
            table: "BasePrices");

        migrationBuilder.AddColumn<int>(
            name: "Unit",
            table: "CatalogItems",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "IsScheduled",
            table: "BasePrices",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_BasePrices_CatalogItemId_EffectiveFromUtc",
            table: "BasePrices",
            columns: new[] { "CatalogItemId", "EffectiveFromUtc" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BasePrices_EffectiveFromUtc",
            table: "BasePrices",
            column: "EffectiveFromUtc",
            filter: "IsScheduled = 1");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_BasePrices_CatalogItemId_EffectiveFromUtc",
            table: "BasePrices");

        migrationBuilder.DropIndex(
            name: "IX_BasePrices_EffectiveFromUtc",
            table: "BasePrices");

        migrationBuilder.DropColumn(
            name: "Unit",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "IsScheduled",
            table: "BasePrices");

        migrationBuilder.CreateIndex(
            name: "IX_BasePrices_CatalogItemId",
            table: "BasePrices",
            column: "CatalogItemId");
    }
}
