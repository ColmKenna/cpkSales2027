using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225112510_AddPriceTiers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PriceTiers",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                PercentOff = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PriceTiers", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "PriceTierProducts",
            columns: table => new
            {
                TierId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                FixedPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                PercentOff = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: true),
                Unit = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PriceTierProducts", x => new { x.TierId, x.ProductId });
                table.CheckConstraint("CK_PriceTierProducts_OnePrice", "(FixedPrice IS NULL AND PercentOff IS NOT NULL) OR (FixedPrice IS NOT NULL AND PercentOff IS NULL)");
                table.ForeignKey(
                    name: "FK_PriceTierProducts_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PriceTierProducts_PriceTiers_TierId",
                    column: x => x.TierId,
                    principalTable: "PriceTiers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PriceTierProducts_ProductId",
            table: "PriceTierProducts",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_PriceTiers_NormalizedName",
            table: "PriceTiers",
            column: "NormalizedName",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PriceTierProducts");

        migrationBuilder.DropTable(
            name: "PriceTiers");
    }
}
