using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224182839_AddProductClassification : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "PrimaryBrandId",
            table: "CatalogItems",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ProfileId",
            table: "CatalogItems",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SupplierId",
            table: "CatalogItems",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Brands",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Brands", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ProductAttributes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductAttributes", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ProductProfiles",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductProfiles", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Suppliers",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Suppliers", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "AlternativeBrands",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BrandId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AlternativeBrands", x => new { x.ProductId, x.BrandId });
                table.ForeignKey(
                    name: "FK_AlternativeBrands_Brands_BrandId",
                    column: x => x.BrandId,
                    principalTable: "Brands",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AlternativeBrands_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductAttributeLinks",
            columns: table => new
            {
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AttributeId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductAttributeLinks", x => new { x.ProductId, x.AttributeId });
                table.ForeignKey(
                    name: "FK_ProductAttributeLinks_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ProductAttributeLinks_ProductAttributes_AttributeId",
                    column: x => x.AttributeId,
                    principalTable: "ProductAttributes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_PrimaryBrandId",
            table: "CatalogItems",
            column: "PrimaryBrandId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_ProfileId",
            table: "CatalogItems",
            column: "ProfileId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_SupplierId",
            table: "CatalogItems",
            column: "SupplierId");

        migrationBuilder.CreateIndex(
            name: "IX_AlternativeBrands_BrandId",
            table: "AlternativeBrands",
            column: "BrandId");

        migrationBuilder.CreateIndex(
            name: "IX_Brands_NormalizedName",
            table: "Brands",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributeLinks_AttributeId",
            table: "ProductAttributeLinks",
            column: "AttributeId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributes_NormalizedName",
            table: "ProductAttributes",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProductProfiles_NormalizedName",
            table: "ProductProfiles",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Suppliers_NormalizedName",
            table: "Suppliers",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogItems_Brands_PrimaryBrandId",
            table: "CatalogItems",
            column: "PrimaryBrandId",
            principalTable: "Brands",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogItems_ProductProfiles_ProfileId",
            table: "CatalogItems",
            column: "ProfileId",
            principalTable: "ProductProfiles",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogItems_Suppliers_SupplierId",
            table: "CatalogItems",
            column: "SupplierId",
            principalTable: "Suppliers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_CatalogItems_Brands_PrimaryBrandId",
            table: "CatalogItems");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogItems_ProductProfiles_ProfileId",
            table: "CatalogItems");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogItems_Suppliers_SupplierId",
            table: "CatalogItems");

        migrationBuilder.DropTable(
            name: "AlternativeBrands");

        migrationBuilder.DropTable(
            name: "ProductAttributeLinks");

        migrationBuilder.DropTable(
            name: "ProductProfiles");

        migrationBuilder.DropTable(
            name: "Suppliers");

        migrationBuilder.DropTable(
            name: "Brands");

        migrationBuilder.DropTable(
            name: "ProductAttributes");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_PrimaryBrandId",
            table: "CatalogItems");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_ProfileId",
            table: "CatalogItems");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_SupplierId",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "PrimaryBrandId",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "ProfileId",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "SupplierId",
            table: "CatalogItems");
    }
}
