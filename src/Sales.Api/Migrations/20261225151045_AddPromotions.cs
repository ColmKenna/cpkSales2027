using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225151045_AddPromotions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines");

        migrationBuilder.DropPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines");

        migrationBuilder.AddColumn<bool>(
            name: "IsReward",
            table: "NotSuppliedLines",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsReward",
            table: "LocationOrderLines",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsInOffer",
            table: "LocationOrderLines",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines",
            columns: new[] { "OrderId", "ProductId", "IsFree", "IsReward" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines",
            columns: new[] { "OrderId", "ProductId", "IsFree", "IsReward" });

        migrationBuilder.CreateTable(
            name: "Promotions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                TriggerProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                TriggerRangeId = table.Column<int>(type: "int", nullable: true),
                TriggerQuantity = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                TriggerUnit = table.Column<int>(type: "int", nullable: false),
                RewardProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RewardQuantity = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                RewardUnit = table.Column<int>(type: "int", nullable: false),
                RewardPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                MaxRepeats = table.Column<int>(type: "int", nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                EndedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Promotions", x => x.Id);
                table.CheckConstraint("CK_Promotions_OneTrigger", "(TriggerProductId IS NULL AND TriggerRangeId IS NOT NULL) OR (TriggerProductId IS NOT NULL AND TriggerRangeId IS NULL)");
                table.ForeignKey(
                    name: "FK_Promotions_CatalogItems_RewardProductId",
                    column: x => x.RewardProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Promotions_CatalogItems_TriggerProductId",
                    column: x => x.TriggerProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Promotions_ProductRanges_TriggerRangeId",
                    column: x => x.TriggerRangeId,
                    principalTable: "ProductRanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "LocationOrderOffers",
            columns: table => new
            {
                OrderId = table.Column<int>(type: "int", nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(13,3)", precision: 13, scale: 3, nullable: false),
                Discount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationOrderOffers", x => new { x.OrderId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_LocationOrderOffers_LocationOrders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "LocationOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_LocationOrderOffers_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrderOffers_PromotionId",
            table: "LocationOrderOffers",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_NormalizedName",
            table: "Promotions",
            column: "NormalizedName",
            unique: true,
            filter: "EndedAtUtc IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_RewardProductId",
            table: "Promotions",
            column: "RewardProductId");

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_TriggerProductId",
            table: "Promotions",
            column: "TriggerProductId");

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_TriggerRangeId",
            table: "Promotions",
            column: "TriggerRangeId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LocationOrderOffers");

        migrationBuilder.DropTable(
            name: "Promotions");

        migrationBuilder.DropPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines");

        migrationBuilder.DropPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "IsReward",
            table: "NotSuppliedLines");

        migrationBuilder.DropColumn(
            name: "IsReward",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "IsInOffer",
            table: "LocationOrderLines");

        migrationBuilder.AddPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines",
            columns: new[] { "OrderId", "ProductId", "IsFree" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines",
            columns: new[] { "OrderId", "ProductId", "IsFree" });
    }
}
