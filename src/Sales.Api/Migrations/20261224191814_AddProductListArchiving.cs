using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224191814_AddProductListArchiving : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsArchived",
            table: "Suppliers",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsArchived",
            table: "ProductProfiles",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsArchived",
            table: "ProductAttributes",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsArchived",
            table: "Brands",
            type: "bit",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsArchived",
            table: "Suppliers");

        migrationBuilder.DropColumn(
            name: "IsArchived",
            table: "ProductProfiles");

        migrationBuilder.DropColumn(
            name: "IsArchived",
            table: "ProductAttributes");

        migrationBuilder.DropColumn(
            name: "IsArchived",
            table: "Brands");
    }
}
