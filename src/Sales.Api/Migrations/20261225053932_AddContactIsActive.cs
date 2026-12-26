using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225053932_AddContactIsActive : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsActive",
            table: "Contacts",
            type: "bit",
            nullable: false,
            defaultValue: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsActive",
            table: "Contacts");
    }
}
