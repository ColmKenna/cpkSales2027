using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224104119_AddContacts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "MainContactId",
            table: "Locations",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Contacts",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CustomerId = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Contacts", x => x.Id);
                table.ForeignKey(
                    name: "FK_Contacts_Customers_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Customers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "LocationContacts",
            columns: table => new
            {
                LocationId = table.Column<int>(type: "int", nullable: false),
                ContactId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationContacts", x => new { x.LocationId, x.ContactId });
                table.ForeignKey(
                    name: "FK_LocationContacts_Contacts_ContactId",
                    column: x => x.ContactId,
                    principalTable: "Contacts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LocationContacts_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Locations_MainContactId",
            table: "Locations",
            column: "MainContactId");

        migrationBuilder.CreateIndex(
            name: "IX_Contacts_CustomerId_NormalizedName",
            table: "Contacts",
            columns: new[] { "CustomerId", "NormalizedName" },
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name" });

        migrationBuilder.CreateIndex(
            name: "IX_LocationContacts_ContactId",
            table: "LocationContacts",
            column: "ContactId");

        migrationBuilder.AddForeignKey(
            name: "FK_Locations_Contacts_MainContactId",
            table: "Locations",
            column: "MainContactId",
            principalTable: "Contacts",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Locations_Contacts_MainContactId",
            table: "Locations");

        migrationBuilder.DropTable(
            name: "LocationContacts");

        migrationBuilder.DropTable(
            name: "Contacts");

        migrationBuilder.DropIndex(
            name: "IX_Locations_MainContactId",
            table: "Locations");

        migrationBuilder.DropColumn(
            name: "MainContactId",
            table: "Locations");
    }
}
