using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226232521_AddOrderAttribution : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AttributedRepId",
            table: "LocationOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_AttributedRepId",
            table: "LocationOrders",
            column: "AttributedRepId");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_State_AttributedRepId_CapturedAtUtc",
            table: "LocationOrders",
            columns: new[] { "State", "AttributedRepId", "CapturedAtUtc" });

        migrationBuilder.AddForeignKey(
            name: "FK_LocationOrders_Reps_AttributedRepId",
            table: "LocationOrders",
            column: "AttributedRepId",
            principalTable: "Reps",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_LocationOrders_Reps_AttributedRepId",
            table: "LocationOrders");

        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_AttributedRepId",
            table: "LocationOrders");

        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_State_AttributedRepId_CapturedAtUtc",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "AttributedRepId",
            table: "LocationOrders");
    }
}
