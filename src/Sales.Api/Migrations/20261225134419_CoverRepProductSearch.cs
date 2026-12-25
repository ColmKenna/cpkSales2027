using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225134419_CoverRepProductSearch : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Name_Sku",
            table: "CatalogItems",
            columns: new[] { "Name", "Sku" })
            .Annotation("SqlServer:Include", new[] { "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "CategoryId", "RestrictionGroupId", "HasLeftRange", "MarkedAs", "ExpectedBack" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Name_Sku",
            table: "CatalogItems");
    }
}
