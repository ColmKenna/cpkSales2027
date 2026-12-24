using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224181021_AddProductMeasures : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_CreatedAtUtc_Sequence",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_CustomerSubjectId_CreatedAtUtc_Sequence",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_CategoryId_Sku",
            table: "CatalogItems");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.AlterColumn<decimal>(
            name: "Quantity",
            table: "Orders",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AddColumn<int>(
            name: "Unit",
            table: "Orders",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AlterColumn<decimal>(
            name: "Quantity",
            table: "LocationOrderLines",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AddColumn<int>(
            name: "Unit",
            table: "LocationOrderLines",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AlterColumn<decimal>(
            name: "Quantity",
            table: "DespatchLines",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AddColumn<decimal>(
            name: "MinimumQuantity",
            table: "CatalogItems",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            defaultValue: 1m);

        migrationBuilder.AddColumn<decimal>(
            name: "QuantityStep",
            table: "CatalogItems",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            defaultValue: 1m);

        migrationBuilder.AlterColumn<decimal>(
            name: "Count",
            table: "CallStockLines",
            type: "decimal(13,3)",
            precision: 13,
            scale: 3,
            nullable: true,
            oldClrType: typeof(int),
            oldType: "int",
            oldNullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Unit",
            table: "CallStockLines",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Unit",
            table: "BasePrices",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CreatedAtUtc", "Sequence" })
            .Annotation("SqlServer:Include", new[] { "Id", "CustomerSubjectId", "CatalogItemId", "ItemName", "Quantity", "Unit", "UnitPrice", "TotalPrice" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerSubjectId_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CustomerSubjectId", "CreatedAtUtc", "Sequence" })
            .Annotation("SqlServer:Include", new[] { "Id", "CatalogItemId", "ItemName", "Quantity", "Unit", "UnitPrice", "TotalPrice" });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_CategoryId_Sku",
            table: "CatalogItems",
            columns: new[] { "CategoryId", "Sku" })
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep" });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "Unit", "MinimumQuantity", "QuantityStep", "RestrictionGroupId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_CreatedAtUtc_Sequence",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_CustomerSubjectId_CreatedAtUtc_Sequence",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_CategoryId_Sku",
            table: "CatalogItems");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "Unit",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Unit",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "MinimumQuantity",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "QuantityStep",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "Unit",
            table: "CallStockLines");

        migrationBuilder.DropColumn(
            name: "Unit",
            table: "BasePrices");

        migrationBuilder.AlterColumn<int>(
            name: "Quantity",
            table: "Orders",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,3)",
            oldPrecision: 9,
            oldScale: 3);

        migrationBuilder.AlterColumn<int>(
            name: "Quantity",
            table: "LocationOrderLines",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,3)",
            oldPrecision: 9,
            oldScale: 3);

        migrationBuilder.AlterColumn<int>(
            name: "Quantity",
            table: "DespatchLines",
            type: "int",
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,3)",
            oldPrecision: 9,
            oldScale: 3);

        migrationBuilder.AlterColumn<int>(
            name: "Count",
            table: "CallStockLines",
            type: "int",
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "decimal(13,3)",
            oldPrecision: 13,
            oldScale: 3,
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CreatedAtUtc", "Sequence" })
            .Annotation("SqlServer:Include", new[] { "Id", "CustomerSubjectId", "CatalogItemId", "ItemName", "Quantity", "UnitPrice", "TotalPrice" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerSubjectId_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CustomerSubjectId", "CreatedAtUtc", "Sequence" })
            .Annotation("SqlServer:Include", new[] { "Id", "CatalogItemId", "ItemName", "Quantity", "UnitPrice", "TotalPrice" });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_CategoryId_Sku",
            table: "CatalogItems",
            columns: new[] { "CategoryId", "Sku" })
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice" });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice", "RestrictionGroupId" });
    }
}
