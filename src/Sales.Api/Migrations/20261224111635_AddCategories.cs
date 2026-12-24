using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224111635_AddCategories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "CategoryId",
            table: "CatalogItems",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Categories",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ParentId = table.Column<int>(type: "int", nullable: true),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Categories", x => x.Id);
                table.ForeignKey(
                    name: "FK_Categories_Categories_ParentId",
                    column: x => x.ParentId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_CategoryId_Sku",
            table: "CatalogItems",
            columns: new[] { "CategoryId", "Sku" })
            .Annotation("SqlServer:Include", new[] { "Name", "UnitPrice" });

        migrationBuilder.CreateIndex(
            name: "IX_Categories_NormalizedName",
            table: "Categories",
            column: "NormalizedName",
            unique: true,
            filter: "ParentId IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Categories_ParentId_NormalizedName",
            table: "Categories",
            columns: new[] { "ParentId", "NormalizedName" },
            unique: true,
            filter: "[ParentId] IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogItems_Categories_CategoryId",
            table: "CatalogItems",
            column: "CategoryId",
            principalTable: "Categories",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_CatalogItems_Categories_CategoryId",
            table: "CatalogItems");

        migrationBuilder.DropTable(
            name: "Categories");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_CategoryId_Sku",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "CategoryId",
            table: "CatalogItems");
    }
}
