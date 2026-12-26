using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224235645_MarkProductsTemporarilyUnavailable : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.AddColumn<DateOnly>(
            name: "ExpectedBack",
            table: "CatalogItems",
            type: "date",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "RestrictionGroupId", "HasLeftRange", "MarkedAs", "ExpectedBack" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "ExpectedBack",
            table: "CatalogItems");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "RestrictionGroupId", "HasLeftRange", "MarkedAs" });
    }
}
