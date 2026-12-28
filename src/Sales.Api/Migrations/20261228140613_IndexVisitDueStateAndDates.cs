using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228140613_IndexVisitDueStateAndDates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_State_EndsOn_LocationId",
            table: "VisitDues",
            columns: new[] { "State", "EndsOn", "LocationId" });

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_State_ScheduledOn_LocationId",
            table: "VisitDues",
            columns: new[] { "State", "ScheduledOn", "LocationId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_VisitDues_State_EndsOn_LocationId",
            table: "VisitDues");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_State_ScheduledOn_LocationId",
            table: "VisitDues");
    }
}
