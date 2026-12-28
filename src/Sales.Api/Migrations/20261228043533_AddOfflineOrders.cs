using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228043533_AddOfflineOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "Prices",
            table: "RepSnapshots",
            type: "varbinary(max)",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "SnapshotId",
            table: "LocationOrders",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_SnapshotId",
            table: "LocationOrders",
            column: "SnapshotId");

        migrationBuilder.AddForeignKey(
            name: "FK_LocationOrders_RepSnapshots_SnapshotId",
            table: "LocationOrders",
            column: "SnapshotId",
            principalTable: "RepSnapshots",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_LocationOrders_RepSnapshots_SnapshotId",
            table: "LocationOrders");

        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_SnapshotId",
            table: "LocationOrders");

        migrationBuilder.DropColumn(
            name: "Prices",
            table: "RepSnapshots");

        migrationBuilder.DropColumn(
            name: "SnapshotId",
            table: "LocationOrders");
    }
}
