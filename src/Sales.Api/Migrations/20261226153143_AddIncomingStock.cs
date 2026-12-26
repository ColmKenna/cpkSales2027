using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226153143_AddIncomingStock : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "IncomingStocks",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: false),
                ExpectedOn = table.Column<DateOnly>(type: "date", nullable: false),
                Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                RecordedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                RemovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_IncomingStocks", x => x.Id);
                table.CheckConstraint("CK_IncomingStocks_Positive", "Quantity > 0");
                table.ForeignKey(
                    name: "FK_IncomingStocks_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_IncomingStocks_ProductId_ExpectedOn",
            table: "IncomingStocks",
            columns: new[] { "ProductId", "ExpectedOn" },
            filter: "RemovedAtUtc IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "IncomingStocks");
    }
}
