using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225132446_AddPriceOverrides : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "DiscountPercent",
            table: "Reps",
            type: "decimal(4,2)",
            precision: 4,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "OverridePrice",
            table: "LocationOrderLines",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "OverrideReason",
            table: "LocationOrderLines",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "PriceBeforeOverride",
            table: "LocationOrderLines",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DiscountPercent",
            table: "Reps");

        migrationBuilder.DropColumn(
            name: "OverridePrice",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "OverrideReason",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "PriceBeforeOverride",
            table: "LocationOrderLines");
    }
}
