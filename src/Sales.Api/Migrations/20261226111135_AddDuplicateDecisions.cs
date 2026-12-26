using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226111135_AddDuplicateDecisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ClosedAtUtc",
            table: "Prospects",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CoveredById",
            table: "Prospects",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<int>(
            name: "DuplicateOfId",
            table: "Prospects",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "MergedIntoId",
            table: "Prospects",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Outcome",
            table: "Prospects",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "DecidedAtUtc",
            table: "DuplicateMatches",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DecidedById",
            table: "DuplicateMatches",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<int>(
            name: "Outcome",
            table: "DuplicateMatches",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_CoveredById",
            table: "Prospects",
            column: "CoveredById");

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_DuplicateOfId",
            table: "Prospects",
            column: "DuplicateOfId");

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_MergedIntoId",
            table: "Prospects",
            column: "MergedIntoId");

        migrationBuilder.AddForeignKey(
            name: "FK_Prospects_Locations_DuplicateOfId",
            table: "Prospects",
            column: "DuplicateOfId",
            principalTable: "Locations",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Prospects_Prospects_MergedIntoId",
            table: "Prospects",
            column: "MergedIntoId",
            principalTable: "Prospects",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_Prospects_Reps_CoveredById",
            table: "Prospects",
            column: "CoveredById",
            principalTable: "Reps",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Prospects_Locations_DuplicateOfId",
            table: "Prospects");

        migrationBuilder.DropForeignKey(
            name: "FK_Prospects_Prospects_MergedIntoId",
            table: "Prospects");

        migrationBuilder.DropForeignKey(
            name: "FK_Prospects_Reps_CoveredById",
            table: "Prospects");

        migrationBuilder.DropIndex(
            name: "IX_Prospects_CoveredById",
            table: "Prospects");

        migrationBuilder.DropIndex(
            name: "IX_Prospects_DuplicateOfId",
            table: "Prospects");

        migrationBuilder.DropIndex(
            name: "IX_Prospects_MergedIntoId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "ClosedAtUtc",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "CoveredById",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "DuplicateOfId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "MergedIntoId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "Outcome",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "DecidedAtUtc",
            table: "DuplicateMatches");

        migrationBuilder.DropColumn(
            name: "DecidedById",
            table: "DuplicateMatches");

        migrationBuilder.DropColumn(
            name: "Outcome",
            table: "DuplicateMatches");
    }
}
