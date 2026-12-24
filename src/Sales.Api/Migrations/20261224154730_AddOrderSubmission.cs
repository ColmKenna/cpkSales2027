using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224154730_AddOrderSubmission : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Revision",
            table: "LocationOrders",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "SubmissionId",
            table: "LocationOrders",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "SubmittedAtUtc",
            table: "LocationOrders",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "UnitPrice",
            table: "LocationOrderLines",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "RemovedOrderLines",
            columns: table => new
            {
                OrderId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RemovedOrderLines", x => new { x.OrderId, x.ProductId });
                table.ForeignKey(
                    name: "FK_RemovedOrderLines_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_RemovedOrderLines_LocationOrders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "LocationOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_RepId_SubmissionId",
            table: "LocationOrders",
            columns: new[] { "RepId", "SubmissionId" },
            unique: true,
            filter: "SubmissionId IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_RemovedOrderLines_ProductId",
            table: "RemovedOrderLines",
            column: "ProductId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RemovedOrderLines");

        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_RepId_SubmissionId",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "Revision",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "SubmissionId",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "SubmittedAtUtc",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "UnitPrice",
            table: "LocationOrderLines");
    }
}
