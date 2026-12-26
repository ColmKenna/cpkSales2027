using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226032336_AddCallOutcomes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_VisitDues_CampaignOutcomes_OutcomeId",
            table: "VisitDues");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_OutcomeId",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "OutcomeId",
            table: "VisitDues");

        migrationBuilder.CreateTable(
            name: "CallOutcomes",
            columns: table => new
            {
                CallId = table.Column<int>(type: "int", nullable: false),
                VisitDueId = table.Column<int>(type: "int", nullable: false),
                OutcomeId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CallOutcomes", x => new { x.CallId, x.VisitDueId });
                table.ForeignKey(
                    name: "FK_CallOutcomes_Calls_CallId",
                    column: x => x.CallId,
                    principalTable: "Calls",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CallOutcomes_CampaignOutcomes_OutcomeId",
                    column: x => x.OutcomeId,
                    principalTable: "CampaignOutcomes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CallOutcomes_VisitDues_VisitDueId",
                    column: x => x.VisitDueId,
                    principalTable: "VisitDues",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CallOutcomes_OutcomeId",
            table: "CallOutcomes",
            column: "OutcomeId");

        migrationBuilder.CreateIndex(
            name: "IX_CallOutcomes_VisitDueId",
            table: "CallOutcomes",
            column: "VisitDueId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CallOutcomes");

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
}
