using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225051448_AddLocationSetup : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "MasterLocationId",
            table: "Locations",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TypeId",
            table: "Locations",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "LocationTypes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationTypes", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Locations_MasterLocationId",
            table: "Locations",
            column: "MasterLocationId");

        migrationBuilder.CreateIndex(
            name: "IX_Locations_TypeId",
            table: "Locations",
            column: "TypeId");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Locations_NotOwnMaster",
            table: "Locations",
            sql: "MasterLocationId <> Id");

        migrationBuilder.CreateIndex(
            name: "IX_LocationTypes_NormalizedName",
            table: "LocationTypes",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_Locations_LocationTypes_TypeId",
            table: "Locations",
            column: "TypeId",
            principalTable: "LocationTypes",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Locations_Locations_MasterLocationId",
            table: "Locations",
            column: "MasterLocationId",
            principalTable: "Locations",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Locations_LocationTypes_TypeId",
            table: "Locations");

        migrationBuilder.DropForeignKey(
            name: "FK_Locations_Locations_MasterLocationId",
            table: "Locations");

        migrationBuilder.DropTable(
            name: "LocationTypes");

        migrationBuilder.DropIndex(
            name: "IX_Locations_MasterLocationId",
            table: "Locations");

        migrationBuilder.DropIndex(
            name: "IX_Locations_TypeId",
            table: "Locations");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Locations_NotOwnMaster",
            table: "Locations");

        migrationBuilder.DropColumn(
            name: "MasterLocationId",
            table: "Locations");

        migrationBuilder.DropColumn(
            name: "TypeId",
            table: "Locations");
    }
}
