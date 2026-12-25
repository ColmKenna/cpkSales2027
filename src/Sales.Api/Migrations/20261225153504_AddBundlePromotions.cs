using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225153504_AddBundlePromotions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Promotions_OneTrigger",
            table: "Promotions");

        migrationBuilder.AlterColumn<int>(
            name: "TriggerUnit",
            table: "Promotions",
            type: "int",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AlterColumn<decimal>(
            name: "TriggerQuantity",
            table: "Promotions",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,3)",
            oldPrecision: 9,
            oldScale: 3);

        migrationBuilder.AlterColumn<int>(
            name: "RewardUnit",
            table: "Promotions",
            type: "int",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AlterColumn<decimal>(
            name: "RewardQuantity",
            table: "Promotions",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,3)",
            oldPrecision: 9,
            oldScale: 3);

        migrationBuilder.AlterColumn<Guid>(
            name: "RewardProductId",
            table: "Promotions",
            type: "uniqueidentifier",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier");

        migrationBuilder.AlterColumn<decimal>(
            name: "RewardPrice",
            table: "Promotions",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true,
            oldClrType: typeof(decimal),
            oldType: "decimal(18,2)",
            oldPrecision: 18,
            oldScale: 2);

        migrationBuilder.AddColumn<decimal>(
            name: "BundlePrice",
            table: "Promotions",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Shape",
            table: "Promotions",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "BuyXGetY");

        migrationBuilder.CreateTable(
            name: "BundleItems",
            columns: table => new
            {
                PromotionId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                Unit = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BundleItems", x => new { x.PromotionId, x.ProductId });
                table.ForeignKey(
                    name: "FK_BundleItems_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BundleItems_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "CK_Promotions_BundlePrice",
            table: "Promotions",
            sql: "Shape <> 'Bundle' OR BundlePrice IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Promotions_OneTrigger",
            table: "Promotions",
            sql: "Shape <> 'BuyXGetY' OR (TriggerProductId IS NULL AND TriggerRangeId IS NOT NULL) OR (TriggerProductId IS NOT NULL AND TriggerRangeId IS NULL)");

        migrationBuilder.CreateIndex(
            name: "IX_BundleItems_ProductId",
            table: "BundleItems",
            column: "ProductId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BundleItems");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Promotions_BundlePrice",
            table: "Promotions");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Promotions_OneTrigger",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "BundlePrice",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "Shape",
            table: "Promotions");

        migrationBuilder.AlterColumn<int>(
            name: "TriggerUnit",
            table: "Promotions",
            type: "int",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "int",
            oldNullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "TriggerQuantity",
            table: "Promotions",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            defaultValue: 0m,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,3)",
            oldPrecision: 9,
            oldScale: 3,
            oldNullable: true);

        migrationBuilder.AlterColumn<int>(
            name: "RewardUnit",
            table: "Promotions",
            type: "int",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "int",
            oldNullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "RewardQuantity",
            table: "Promotions",
            type: "decimal(9,3)",
            precision: 9,
            scale: 3,
            nullable: false,
            defaultValue: 0m,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,3)",
            oldPrecision: 9,
            oldScale: 3,
            oldNullable: true);

        migrationBuilder.AlterColumn<Guid>(
            name: "RewardProductId",
            table: "Promotions",
            type: "uniqueidentifier",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uniqueidentifier",
            oldNullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "RewardPrice",
            table: "Promotions",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: false,
            defaultValue: 0m,
            oldClrType: typeof(decimal),
            oldType: "decimal(18,2)",
            oldPrecision: 18,
            oldScale: 2,
            oldNullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Promotions_OneTrigger",
            table: "Promotions",
            sql: "(TriggerProductId IS NULL AND TriggerRangeId IS NOT NULL) OR (TriggerProductId IS NOT NULL AND TriggerRangeId IS NULL)");
    }
}
