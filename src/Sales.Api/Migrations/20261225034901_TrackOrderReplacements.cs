using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225034901_TrackOrderReplacements : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OrderReplacements",
            columns: table => new
            {
                OrderId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ReplacementId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderReplacements", x => new { x.OrderId, x.ProductId, x.ReplacementId });
                table.ForeignKey(
                    name: "FK_OrderReplacements_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_OrderReplacements_CatalogItems_ReplacementId",
                    column: x => x.ReplacementId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_OrderReplacements_LocationOrders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "LocationOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OrderReplacements_ProductId",
            table: "OrderReplacements",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_OrderReplacements_ReplacementId",
            table: "OrderReplacements",
            column: "ReplacementId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderReplacements");
    }
}
