using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225114502_AddBasePriceWhenSet : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "BasePriceWhenSet",
            table: "PriceTierProducts",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        // Nothing recorded what the base price was for the fixed prices that are already saved, so those start from the
        // base price now. EXEC, because a migration script is checked as a whole before the column exists.
        migrationBuilder.Sql("""
            EXEC(N'UPDATE own SET BasePriceWhenSet = item.UnitPrice
            FROM PriceTierProducts own JOIN CatalogItems item ON item.Id = own.ProductId
            WHERE own.FixedPrice IS NOT NULL');
            """);

        migrationBuilder.AddCheckConstraint(
            name: "CK_PriceTierProducts_BasePriceWhenSet",
            table: "PriceTierProducts",
            sql: "(FixedPrice IS NULL AND BasePriceWhenSet IS NULL) OR (FixedPrice IS NOT NULL AND BasePriceWhenSet IS NOT NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_PriceTierProducts_BasePriceWhenSet",
            table: "PriceTierProducts");

        migrationBuilder.DropColumn(
            name: "BasePriceWhenSet",
            table: "PriceTierProducts");
    }
}
