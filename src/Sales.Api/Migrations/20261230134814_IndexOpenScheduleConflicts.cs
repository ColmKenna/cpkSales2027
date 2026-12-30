using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261230134814_IndexOpenScheduleConflicts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_ScheduleConflicts_Open",
            table: "ScheduleConflicts",
            columns: new[] { "MoveId", "VisitDueId" },
            filter: "EndedAtUtc IS NULL")
            .Annotation("SqlServer:Include", new[] { "EndedAtUtc", "Reason", "State", "StartsOn", "EndsOn", "ScheduledOn", "MakerId", "RaisedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ScheduleConflicts_Open",
            table: "ScheduleConflicts");
    }
}
