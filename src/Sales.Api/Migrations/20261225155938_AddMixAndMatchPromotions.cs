using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225155938_AddMixAndMatchPromotions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "CategoryId",
            table: "Promotions",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "RangeId",
            table: "Promotions",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "SetPrice",
            table: "Promotions",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SetQuantity",
            table: "Promotions",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "MixAndMatchProducts",
            columns: table => new
            {
                PromotionId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MixAndMatchProducts", x => new { x.PromotionId, x.ProductId });
                table.ForeignKey(
                    name: "FK_MixAndMatchProducts_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MixAndMatchProducts_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OfferMatches",
            columns: table => new
            {
                OrderId = table.Column<int>(type: "int", nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OfferMatches", x => new { x.OrderId, x.PromotionId, x.ProductId });
                table.ForeignKey(
                    name: "FK_OfferMatches_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_OfferMatches_LocationOrderOffers_OrderId_PromotionId",
                    columns: x => new { x.OrderId, x.PromotionId },
                    principalTable: "LocationOrderOffers",
                    principalColumns: new[] { "OrderId", "PromotionId" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_CategoryId",
            table: "Promotions",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_RangeId",
            table: "Promotions",
            column: "RangeId");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Promotions_MixAndMatch",
            table: "Promotions",
            sql: "Shape <> 'MixAndMatch' OR (SetQuantity IS NOT NULL AND SetPrice IS NOT NULL AND (RangeId IS NULL OR CategoryId IS NULL))");

        migrationBuilder.CreateIndex(
            name: "IX_MixAndMatchProducts_ProductId",
            table: "MixAndMatchProducts",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_OfferMatches_ProductId",
            table: "OfferMatches",
            column: "ProductId");

        migrationBuilder.AddForeignKey(
            name: "FK_Promotions_Categories_CategoryId",
            table: "Promotions",
            column: "CategoryId",
            principalTable: "Categories",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Promotions_ProductRanges_RangeId",
            table: "Promotions",
            column: "RangeId",
            principalTable: "ProductRanges",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Promotions_Categories_CategoryId",
            table: "Promotions");

        migrationBuilder.DropForeignKey(
            name: "FK_Promotions_ProductRanges_RangeId",
            table: "Promotions");

        migrationBuilder.DropTable(
            name: "MixAndMatchProducts");

        migrationBuilder.DropTable(
            name: "OfferMatches");

        migrationBuilder.DropIndex(
            name: "IX_Promotions_CategoryId",
            table: "Promotions");

        migrationBuilder.DropIndex(
            name: "IX_Promotions_RangeId",
            table: "Promotions");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Promotions_MixAndMatch",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "CategoryId",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "RangeId",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "SetPrice",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "SetQuantity",
            table: "Promotions");
    }
}
