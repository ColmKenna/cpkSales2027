using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224122552_AddBasePrices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BasePrices",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CatalogItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                EffectiveFromUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BasePrices", x => x.Id);
                table.ForeignKey(
                    name: "FK_BasePrices_CatalogItems_CatalogItemId",
                    column: x => x.CatalogItemId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BasePrices_CatalogItemId",
            table: "BasePrices",
            column: "CatalogItemId");

        // Each existing item's history starts with the price it has now. When that price took effect is unknown.
        migrationBuilder.Sql(
            "INSERT INTO [BasePrices] ([CatalogItemId], [Price]) SELECT [Id], [UnitPrice] FROM [CatalogItems];");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BasePrices");
    }
}
