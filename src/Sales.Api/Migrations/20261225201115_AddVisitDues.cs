using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225201115_AddVisitDues : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "VisitDues",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                LocationId = table.Column<int>(type: "int", nullable: false),
                StartsOn = table.Column<DateOnly>(type: "date", nullable: false),
                EndsOn = table.Column<DateOnly>(type: "date", nullable: false),
                State = table.Column<int>(type: "int", nullable: false),
                CallId = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VisitDues", x => x.Id);
                table.ForeignKey(
                    name: "FK_VisitDues_Calls_CallId",
                    column: x => x.CallId,
                    principalTable: "Calls",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_VisitDues_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_CallId",
            table: "VisitDues",
            column: "CallId");

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_LocationId_StartsOn",
            table: "VisitDues",
            columns: new[] { "LocationId", "StartsOn" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "VisitDues");
    }
}
