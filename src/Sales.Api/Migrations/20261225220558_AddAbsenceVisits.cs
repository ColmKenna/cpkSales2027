using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225220558_AddAbsenceVisits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "ExtendedFrom",
            table: "VisitDues",
            type: "date",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AbsenceVisits",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AbsenceId = table.Column<int>(type: "int", nullable: false),
                VisitDueId = table.Column<int>(type: "int", nullable: false),
                WasScheduledOn = table.Column<DateOnly>(type: "date", nullable: true),
                Decision = table.Column<int>(type: "int", nullable: true),
                ExtendedTo = table.Column<DateOnly>(type: "date", nullable: true),
                CoveringRepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2"),
                DecidedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2"),
                DecidedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AbsenceVisits", x => x.Id);
                table.ForeignKey(
                    name: "FK_AbsenceVisits_PlannedAbsences_AbsenceId",
                    column: x => x.AbsenceId,
                    principalTable: "PlannedAbsences",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AbsenceVisits_Reps_CoveringRepId",
                    column: x => x.CoveringRepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AbsenceVisits_VisitDues_VisitDueId",
                    column: x => x.VisitDueId,
                    principalTable: "VisitDues",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AbsenceVisits_AbsenceId_VisitDueId",
            table: "AbsenceVisits",
            columns: new[] { "AbsenceId", "VisitDueId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AbsenceVisits_CoveringRepId",
            table: "AbsenceVisits",
            column: "CoveringRepId");

        migrationBuilder.CreateIndex(
            name: "IX_AbsenceVisits_VisitDueId",
            table: "AbsenceVisits",
            column: "VisitDueId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AbsenceVisits");

        migrationBuilder.DropColumn(
            name: "ExtendedFrom",
            table: "VisitDues");
    }
}
