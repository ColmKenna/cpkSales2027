using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225072057_AddContactTypes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsArchived",
            table: "LocationTypes",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "TypeId",
            table: "Contacts",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ContactTypes",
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
                table.PrimaryKey("PK_ContactTypes", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Contacts_TypeId",
            table: "Contacts",
            column: "TypeId");

        migrationBuilder.CreateIndex(
            name: "IX_ContactTypes_NormalizedName",
            table: "ContactTypes",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_Contacts_ContactTypes_TypeId",
            table: "Contacts",
            column: "TypeId",
            principalTable: "ContactTypes",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Contacts_ContactTypes_TypeId",
            table: "Contacts");

        migrationBuilder.DropTable(
            name: "ContactTypes");

        migrationBuilder.DropIndex(
            name: "IX_Contacts_TypeId",
            table: "Contacts");

        migrationBuilder.DropColumn(
            name: "IsArchived",
            table: "LocationTypes");

        migrationBuilder.DropColumn(
            name: "TypeId",
            table: "Contacts");
    }
}
