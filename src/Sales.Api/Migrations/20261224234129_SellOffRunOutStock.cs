using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224234129_SellOffRunOutStock : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrderLines_ProductId",
            table: "LocationOrderLines");

        migrationBuilder.AddColumn<decimal>(
            name: "QuantityBeforeRunOut",
            table: "LocationOrderLines",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "RunOutQuantity",
            table: "CatalogItems",
            type: "decimal(12,3)",
            precision: 12,
            scale: 3,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "RunOutSinceUtc",
            table: "CatalogItems",
            type: "datetime2",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CatalogItemId_CreatedAtUtc",
            table: "Orders",
            columns: new[] { "CatalogItemId", "CreatedAtUtc" })
            .Annotation("SqlServer:Include", new[] { "Quantity", "Unit" });

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrderLines_ProductId",
            table: "LocationOrderLines",
            column: "ProductId")
            .Annotation("SqlServer:Include", new[] { "Quantity", "Unit", "QuantityBeforeRunOut" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_CatalogItemId_CreatedAtUtc",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_LocationOrderLines_ProductId",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "QuantityBeforeRunOut",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "RunOutQuantity",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "RunOutSinceUtc",
            table: "CatalogItems");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrderLines_ProductId",
            table: "LocationOrderLines",
            column: "ProductId");
    }
}
