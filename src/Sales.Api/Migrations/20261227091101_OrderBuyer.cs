using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261227091101_OrderBuyer : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "CustomerContactId",
            table: "LocationOrders",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_CustomerContactId_CapturedAtUtc",
            table: "LocationOrders",
            columns: new[] { "CustomerContactId", "CapturedAtUtc" },
            filter: "CustomerContactId IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "FK_LocationOrders_Contacts_CustomerContactId",
            table: "LocationOrders",
            column: "CustomerContactId",
            principalTable: "Contacts",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_LocationOrders_Contacts_CustomerContactId",
            table: "LocationOrders");

        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_CustomerContactId_CapturedAtUtc",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "CustomerContactId",
            table: "LocationOrders");
    }
}
