using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224220741_AddProductRanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ProductRanges",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                IsArchived = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductRanges", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "RangeProducts",
            columns: table => new
            {
                RangeId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RangeProducts", x => new { x.RangeId, x.ProductId });
                table.ForeignKey(
                    name: "FK_RangeProducts_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_RangeProducts_ProductRanges_RangeId",
                    column: x => x.RangeId,
                    principalTable: "ProductRanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ProductRanges_NormalizedName",
            table: "ProductRanges",
            column: "NormalizedName",
            unique: true,
            filter: "IsArchived = 0");

        migrationBuilder.CreateIndex(
            name: "IX_RangeProducts_ProductId",
            table: "RangeProducts",
            column: "ProductId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RangeProducts");

        migrationBuilder.DropTable(
            name: "ProductRanges");
    }
}
