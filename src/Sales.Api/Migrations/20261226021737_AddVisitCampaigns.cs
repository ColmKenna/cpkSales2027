using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226021737_AddVisitCampaigns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_VisitDues_LocationId_StartsOn",
            table: "VisitDues");

        migrationBuilder.AddColumn<int>(
            name: "CampaignId",
            table: "VisitDues",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsOneOff",
            table: "VisitDues",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "RoutedToId",
            table: "VisitDues",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.CreateTable(
            name: "DueReasonTypes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Icon = table.Column<int>(type: "int", nullable: false),
                Colour = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DueReasonTypes", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "VisitCampaigns",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Key = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                ReasonTypeId = table.Column<int>(type: "int", nullable: true),
                CreatedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VisitCampaigns", x => x.Id);
                table.ForeignKey(
                    name: "FK_VisitCampaigns_DueReasonTypes_ReasonTypeId",
                    column: x => x.ReasonTypeId,
                    principalTable: "DueReasonTypes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CampaignOutcomes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CampaignId = table.Column<int>(type: "int", nullable: false),
                Position = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                CompletesVisit = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CampaignOutcomes", x => x.Id);
                table.ForeignKey(
                    name: "FK_CampaignOutcomes_VisitCampaigns_CampaignId",
                    column: x => x.CampaignId,
                    principalTable: "VisitCampaigns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "DueReasonTypes",
            columns: new[] { "Id", "Colour", "Icon", "Name" },
            values: new object[,]
            {
                { 1, 1, 1, "Order deadline" },
                { 2, 4, 2, "Range launch" },
                { 3, 3, 3, "Promotion" },
                { 4, 2, 4, "Problem to solve" }
            });

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_CampaignId_LocationId",
            table: "VisitDues",
            columns: new[] { "CampaignId", "LocationId" },
            unique: true,
            filter: "CampaignId IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_LocationId_StartsOn",
            table: "VisitDues",
            columns: new[] { "LocationId", "StartsOn" },
            unique: true,
            filter: "IsOneOff = 0");

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_RoutedToId",
            table: "VisitDues",
            column: "RoutedToId");

        migrationBuilder.CreateIndex(
            name: "IX_CampaignOutcomes_CampaignId_Position",
            table: "CampaignOutcomes",
            columns: new[] { "CampaignId", "Position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_VisitCampaigns_Key",
            table: "VisitCampaigns",
            column: "Key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_VisitCampaigns_ReasonTypeId",
            table: "VisitCampaigns",
            column: "ReasonTypeId");

        migrationBuilder.AddForeignKey(
            name: "FK_VisitDues_Reps_RoutedToId",
            table: "VisitDues",
            column: "RoutedToId",
            principalTable: "Reps",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_VisitDues_VisitCampaigns_CampaignId",
            table: "VisitDues",
            column: "CampaignId",
            principalTable: "VisitCampaigns",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_VisitDues_Reps_RoutedToId",
            table: "VisitDues");

        migrationBuilder.DropForeignKey(
            name: "FK_VisitDues_VisitCampaigns_CampaignId",
            table: "VisitDues");

        migrationBuilder.DropTable(
            name: "CampaignOutcomes");

        migrationBuilder.DropTable(
            name: "VisitCampaigns");

        migrationBuilder.DropTable(
            name: "DueReasonTypes");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_CampaignId_LocationId",
            table: "VisitDues");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_LocationId_StartsOn",
            table: "VisitDues");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_RoutedToId",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "CampaignId",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "IsOneOff",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "RoutedToId",
            table: "VisitDues");

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_LocationId_StartsOn",
            table: "VisitDues",
            columns: new[] { "LocationId", "StartsOn" },
            unique: true);
    }
}
