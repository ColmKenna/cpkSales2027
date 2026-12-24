using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224124436_AddRestrictionGroups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "RestrictionGroupId",
            table: "CatalogItems",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "RestrictionGroups",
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
                table.PrimaryKey("PK_RestrictionGroups", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_RestrictionGroupId",
            table: "CatalogItems",
            column: "RestrictionGroupId");

        migrationBuilder.CreateIndex(
            name: "IX_RestrictionGroups_NormalizedName",
            table: "RestrictionGroups",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogItems_RestrictionGroups_RestrictionGroupId",
            table: "CatalogItems",
            column: "RestrictionGroupId",
            principalTable: "RestrictionGroups",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_CatalogItems_RestrictionGroups_RestrictionGroupId",
            table: "CatalogItems");

        migrationBuilder.DropTable(
            name: "RestrictionGroups");

        migrationBuilder.DropIndex(
            name: "IX_CatalogItems_RestrictionGroupId",
            table: "CatalogItems");

        migrationBuilder.DropColumn(
            name: "RestrictionGroupId",
            table: "CatalogItems");
    }
}
