using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224224223_TrackProductsThatLeftARange : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.AddColumn<bool>(
            name: "HasLeftRange",
            table: "CatalogItems",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "RestrictionGroupId", "HasLeftRange" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "HasLeftRange",
            table: "CatalogItems");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "RestrictionGroupId" });
    }
}
