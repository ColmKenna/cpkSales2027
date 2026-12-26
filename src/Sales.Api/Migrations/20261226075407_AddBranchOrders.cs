using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226075407_AddBranchOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "OrderedById",
            table: "LocationOrders",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SplitFromId",
            table: "LocationOrders",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_OrderedById_RepId",
            table: "LocationOrders",
            columns: new[] { "OrderedById", "RepId" },
            filter: "OrderedById IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "FK_LocationOrders_Locations_OrderedById",
            table: "LocationOrders",
            column: "OrderedById",
            principalTable: "Locations",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_LocationOrders_Locations_OrderedById",
            table: "LocationOrders");

        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_OrderedById_RepId",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "OrderedById",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "SplitFromId",
            table: "LocationOrders");
    }
}
