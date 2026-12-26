using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226115051_AddProspectConversion : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Customers_NormalizedName",
            table: "Customers");

        migrationBuilder.AddColumn<DateTime>(
            name: "ConvertedAtUtc",
            table: "Prospects",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ConvertedByOrderId",
            table: "Prospects",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "LocationId",
            table: "Prospects",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsProspect",
            table: "Customers",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_ConvertedByOrderId",
            table: "Prospects",
            column: "ConvertedByOrderId");

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_LocationId",
            table: "Prospects",
            column: "LocationId",
            unique: true,
            filter: "[LocationId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Customers_NormalizedName",
            table: "Customers",
            column: "NormalizedName",
            unique: true,
            filter: "IsProspect = 0")
            .Annotation("SqlServer:Include", new[] { "Name" });

        migrationBuilder.AddForeignKey(
            name: "FK_Prospects_LocationOrders_ConvertedByOrderId",
            table: "Prospects",
            column: "ConvertedByOrderId",
            principalTable: "LocationOrders",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Prospects_Locations_LocationId",
            table: "Prospects",
            column: "LocationId",
            principalTable: "Locations",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Prospects_LocationOrders_ConvertedByOrderId",
            table: "Prospects");

        migrationBuilder.DropForeignKey(
            name: "FK_Prospects_Locations_LocationId",
            table: "Prospects");

        migrationBuilder.DropIndex(
            name: "IX_Prospects_ConvertedByOrderId",
            table: "Prospects");

        migrationBuilder.DropIndex(
            name: "IX_Prospects_LocationId",
            table: "Prospects");

        migrationBuilder.DropIndex(
            name: "IX_Customers_NormalizedName",
            table: "Customers");

        migrationBuilder.DropColumn(
            name: "ConvertedAtUtc",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "ConvertedByOrderId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "LocationId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "IsProspect",
            table: "Customers");

        migrationBuilder.CreateIndex(
            name: "IX_Customers_NormalizedName",
            table: "Customers",
            column: "NormalizedName",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Name" });
    }
}
