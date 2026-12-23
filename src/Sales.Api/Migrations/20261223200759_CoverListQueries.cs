using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261223200759_CoverListQueries : Migration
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
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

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
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice" });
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
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CreatedAtUtc", "Sequence" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerSubjectId_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CustomerSubjectId", "CreatedAtUtc", "Sequence" });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true);
    }
}
