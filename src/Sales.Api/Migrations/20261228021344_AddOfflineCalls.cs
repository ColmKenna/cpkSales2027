using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228021344_AddOfflineCalls : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "LocationIds",
            table: "RepSnapshots",
            type: "nvarchar(max)",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<Guid>(
            name: "SnapshotId",
            table: "Calls",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Calls_SnapshotId",
            table: "Calls",
            column: "SnapshotId");

        migrationBuilder.AddForeignKey(
            name: "FK_Calls_RepSnapshots_SnapshotId",
            table: "Calls",
            column: "SnapshotId",
            principalTable: "RepSnapshots",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Calls_RepSnapshots_SnapshotId",
            table: "Calls");

        migrationBuilder.DropIndex(
            name: "IX_Calls_SnapshotId",
            table: "Calls");

        migrationBuilder.DropColumn(
            name: "LocationIds",
            table: "RepSnapshots");

        migrationBuilder.DropColumn(
            name: "SnapshotId",
            table: "Calls");
    }
}
