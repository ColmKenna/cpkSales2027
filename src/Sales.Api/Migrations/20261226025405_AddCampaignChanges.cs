using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226025405_AddCampaignChanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "CancelledAtUtc",
            table: "VisitDues",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CancelledById",
            table: "VisitDues",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<int>(
            name: "OutcomeId",
            table: "VisitDues",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_OutcomeId",
            table: "VisitDues",
            column: "OutcomeId");

        migrationBuilder.AddForeignKey(
            name: "FK_VisitDues_CampaignOutcomes_OutcomeId",
            table: "VisitDues",
            column: "OutcomeId",
            principalTable: "CampaignOutcomes",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_VisitDues_CampaignOutcomes_OutcomeId",
            table: "VisitDues");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_OutcomeId",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "CancelledAtUtc",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "CancelledById",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "OutcomeId",
            table: "VisitDues");
    }
}
