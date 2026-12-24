using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224232448_MarkProductsDiscontinuing : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.AddColumn<int>(
            name: "MarkedAs",
            table: "CatalogItems",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "RestrictionGroupId", "HasLeftRange", "MarkedAs" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "MarkedAs",
            table: "CatalogItems");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "RestrictionGroupId", "HasLeftRange" });
    }
}
