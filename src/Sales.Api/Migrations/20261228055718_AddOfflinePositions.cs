using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228055718_AddOfflinePositions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationPositions_RepId",
            table: "LocationPositions");

        migrationBuilder.AddColumn<Guid>(
            name: "SubmissionId",
            table: "LocationPositions",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_LocationPositions_RepId_SubmissionId",
            table: "LocationPositions",
            columns: new[] { "RepId", "SubmissionId" },
            unique: true,
            filter: "SubmissionId IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationPositions_RepId_SubmissionId",
            table: "LocationPositions");

        migrationBuilder.DropColumn(
            name: "SubmissionId",
            table: "LocationPositions");

        migrationBuilder.CreateIndex(
            name: "IX_LocationPositions_RepId",
            table: "LocationPositions",
            column: "RepId");
    }
}
