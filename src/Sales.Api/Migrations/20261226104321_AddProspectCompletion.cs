using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226104321_AddProspectCompletion : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Address",
            table: "Prospects",
            type: "nvarchar(300)",
            maxLength: 300,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "LocationTypeId",
            table: "Prospects",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MainContact",
            table: "Prospects",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Revision",
            table: "Prospects",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_LocationTypeId",
            table: "Prospects",
            column: "LocationTypeId");

        migrationBuilder.AddForeignKey(
            name: "FK_Prospects_LocationTypes_LocationTypeId",
            table: "Prospects",
            column: "LocationTypeId",
            principalTable: "LocationTypes",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Prospects_LocationTypes_LocationTypeId",
            table: "Prospects");

        migrationBuilder.DropIndex(
            name: "IX_Prospects_LocationTypeId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "Address",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "LocationTypeId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "MainContact",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "Revision",
            table: "Prospects");
    }
}
