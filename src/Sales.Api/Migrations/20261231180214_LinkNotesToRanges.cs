using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261231180214_LinkNotesToRanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "RangeId",
            table: "ProspectSellingNotes",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "RangeId",
            table: "CompetitorNotes",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProspectSellingNotes_RangeId",
            table: "ProspectSellingNotes",
            column: "RangeId");

        migrationBuilder.CreateIndex(
            name: "IX_CompetitorNotes_RangeId",
            table: "CompetitorNotes",
            column: "RangeId");

        migrationBuilder.AddForeignKey(
            name: "FK_CompetitorNotes_ProductRanges_RangeId",
            table: "CompetitorNotes",
            column: "RangeId",
            principalTable: "ProductRanges",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_ProspectSellingNotes_ProductRanges_RangeId",
            table: "ProspectSellingNotes",
            column: "RangeId",
            principalTable: "ProductRanges",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_CompetitorNotes_ProductRanges_RangeId",
            table: "CompetitorNotes");

        migrationBuilder.DropForeignKey(
            name: "FK_ProspectSellingNotes_ProductRanges_RangeId",
            table: "ProspectSellingNotes");

        migrationBuilder.DropIndex(
            name: "IX_ProspectSellingNotes_RangeId",
            table: "ProspectSellingNotes");

        migrationBuilder.DropIndex(
            name: "IX_CompetitorNotes_RangeId",
            table: "CompetitorNotes");

        migrationBuilder.DropColumn(
            name: "RangeId",
            table: "ProspectSellingNotes");

        migrationBuilder.DropColumn(
            name: "RangeId",
            table: "CompetitorNotes");
    }
}
