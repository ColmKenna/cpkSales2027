using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228064915_AddScheduleConflicts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "VisitMoves",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                LocationId = table.Column<int>(type: "int", nullable: false),
                OneOffId = table.Column<int>(type: "int", nullable: true),
                From = table.Column<DateOnly>(type: "date", nullable: true),
                Day = table.Column<DateOnly>(type: "date", nullable: true),
                CapturedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                Changes = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VisitMoves", x => x.Id);
                table.ForeignKey(
                    name: "FK_VisitMoves_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_VisitMoves_RepSnapshots_SnapshotId",
                    column: x => x.SnapshotId,
                    principalTable: "RepSnapshots",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_VisitMoves_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ScheduleConflicts",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MoveId = table.Column<int>(type: "int", nullable: false),
                VisitDueId = table.Column<int>(type: "int", nullable: true),
                Reason = table.Column<int>(type: "int", nullable: false),
                RaisedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                State = table.Column<int>(type: "int", nullable: true),
                StartsOn = table.Column<DateOnly>(type: "date", nullable: true),
                EndsOn = table.Column<DateOnly>(type: "date", nullable: true),
                ScheduledOn = table.Column<DateOnly>(type: "date", nullable: true),
                MakerId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2"),
                End = table.Column<int>(type: "int", nullable: true),
                EndedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                EndedDay = table.Column<DateOnly>(type: "date", nullable: true),
                EndedMakerId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ScheduleConflicts", x => x.Id);
                table.ForeignKey(
                    name: "FK_ScheduleConflicts_Reps_EndedMakerId",
                    column: x => x.EndedMakerId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ScheduleConflicts_Reps_MakerId",
                    column: x => x.MakerId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ScheduleConflicts_VisitDues_VisitDueId",
                    column: x => x.VisitDueId,
                    principalTable: "VisitDues",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_ScheduleConflicts_VisitMoves_MoveId",
                    column: x => x.MoveId,
                    principalTable: "VisitMoves",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ScheduleConflicts_EndedAtUtc",
            table: "ScheduleConflicts",
            column: "EndedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_ScheduleConflicts_EndedMakerId",
            table: "ScheduleConflicts",
            column: "EndedMakerId");

        migrationBuilder.CreateIndex(
            name: "IX_ScheduleConflicts_MakerId",
            table: "ScheduleConflicts",
            column: "MakerId");

        migrationBuilder.CreateIndex(
            name: "IX_ScheduleConflicts_MoveId",
            table: "ScheduleConflicts",
            column: "MoveId");

        migrationBuilder.CreateIndex(
            name: "IX_ScheduleConflicts_VisitDueId",
            table: "ScheduleConflicts",
            column: "VisitDueId");

        migrationBuilder.CreateIndex(
            name: "IX_VisitMoves_LocationId",
            table: "VisitMoves",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_VisitMoves_RepId_SubmissionId",
            table: "VisitMoves",
            columns: new[] { "RepId", "SubmissionId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_VisitMoves_SnapshotId",
            table: "VisitMoves",
            column: "SnapshotId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ScheduleConflicts");

        migrationBuilder.DropTable(
            name: "VisitMoves");
    }
}
