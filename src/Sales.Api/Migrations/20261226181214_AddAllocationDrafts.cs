using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226181214_AddAllocationDrafts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AllocationDrafts",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SavedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                SavedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                Revision = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AllocationDrafts", x => x.ProductId);
                table.ForeignKey(
                    name: "FK_AllocationDrafts_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "AllocationDraftIncomings",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                IncomingStockId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AllocationDraftIncomings", x => new { x.ProductId, x.IncomingStockId });
                table.ForeignKey(
                    name: "FK_AllocationDraftIncomings_AllocationDrafts_ProductId",
                    column: x => x.ProductId,
                    principalTable: "AllocationDrafts",
                    principalColumn: "ProductId",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AllocationDraftIncomings_IncomingStocks_IncomingStockId",
                    column: x => x.IncomingStockId,
                    principalTable: "IncomingStocks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AllocationDraftLines",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrderId = table.Column<int>(type: "int", nullable: false),
                AllocatedQuantity = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AllocationDraftLines", x => new { x.ProductId, x.OrderId });
                table.CheckConstraint("CK_AllocationDraftLines_NonNegative", "AllocatedQuantity >= 0");
                table.ForeignKey(
                    name: "FK_AllocationDraftLines_AllocationDrafts_ProductId",
                    column: x => x.ProductId,
                    principalTable: "AllocationDrafts",
                    principalColumn: "ProductId",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AllocationDraftLines_LocationOrders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "LocationOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AllocationDraftIncomings_IncomingStockId",
            table: "AllocationDraftIncomings",
            column: "IncomingStockId");

        migrationBuilder.CreateIndex(
            name: "IX_AllocationDraftLines_OrderId",
            table: "AllocationDraftLines",
            column: "OrderId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AllocationDraftIncomings");

        migrationBuilder.DropTable(
            name: "AllocationDraftLines");

        migrationBuilder.DropTable(
            name: "AllocationDrafts");
    }
}
