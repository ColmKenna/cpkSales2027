using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225162815_AddSpendThresholdPromotions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "MinimumSpend",
            table: "Promotions",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "OrderDiscount",
            table: "Promotions",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "CK_Promotions_SpendThreshold",
            table: "Promotions",
            sql: "Shape <> 'SpendThreshold' OR (MinimumSpend IS NOT NULL AND OrderDiscount IS NOT NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Promotions_SpendThreshold",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "MinimumSpend",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "OrderDiscount",
            table: "Promotions");
    }
}
