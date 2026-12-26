using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226064720_AddMultiBranchOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "MultiBranchOrders",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MasterLocationId = table.Column<int>(type: "int", nullable: false),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                StartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                Revision = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MultiBranchOrders", x => x.Id);
                table.ForeignKey(
                    name: "FK_MultiBranchOrders_Locations_MasterLocationId",
                    column: x => x.MasterLocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MultiBranchOrders_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "MultiBranchOrderBranches",
            columns: table => new
            {
                OrderId = table.Column<int>(type: "int", nullable: false),
                LocationId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MultiBranchOrderBranches", x => new { x.OrderId, x.LocationId });
                table.ForeignKey(
                    name: "FK_MultiBranchOrderBranches_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MultiBranchOrderBranches_MultiBranchOrders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "MultiBranchOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MultiBranchOrderLines",
            columns: table => new
            {
                OrderId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false),
                Unit = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MultiBranchOrderLines", x => new { x.OrderId, x.ProductId });
                table.ForeignKey(
                    name: "FK_MultiBranchOrderLines_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MultiBranchOrderLines_MultiBranchOrders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "MultiBranchOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MultiBranchOrderAdjustments",
            columns: table => new
            {
                OrderId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LocationId = table.Column<int>(type: "int", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(9,3)", precision: 9, scale: 3, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MultiBranchOrderAdjustments", x => new { x.OrderId, x.ProductId, x.LocationId });
                table.ForeignKey(
                    name: "FK_MultiBranchOrderAdjustments_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MultiBranchOrderAdjustments_MultiBranchOrderLines_OrderId_ProductId",
                    columns: x => new { x.OrderId, x.ProductId },
                    principalTable: "MultiBranchOrderLines",
                    principalColumns: new[] { "OrderId", "ProductId" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrderAdjustments_LocationId",
            table: "MultiBranchOrderAdjustments",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrderBranches_LocationId",
            table: "MultiBranchOrderBranches",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrderLines_ProductId",
            table: "MultiBranchOrderLines",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrders_MasterLocationId_RepId",
            table: "MultiBranchOrders",
            columns: new[] { "MasterLocationId", "RepId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrders_RepId",
            table: "MultiBranchOrders",
            column: "RepId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "MultiBranchOrderAdjustments");

        migrationBuilder.DropTable(
            name: "MultiBranchOrderBranches");

        migrationBuilder.DropTable(
            name: "MultiBranchOrderLines");

        migrationBuilder.DropTable(
            name: "MultiBranchOrders");
    }
}
