using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224142008_AddCallsAndLocationOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Calls",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                LocationId = table.Column<int>(type: "int", nullable: false),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                Channel = table.Column<int>(type: "int", nullable: false),
                CapturedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Calls", x => x.Id);
                table.ForeignKey(
                    name: "FK_Calls_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Calls_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "LocationOrders",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                LocationId = table.Column<int>(type: "int", nullable: false),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                CallId = table.Column<int>(type: "int", nullable: true),
                State = table.Column<int>(type: "int", nullable: false),
                CapturedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocationOrders", x => x.Id);
                table.ForeignKey(
                    name: "FK_LocationOrders_Calls_CallId",
                    column: x => x.CallId,
                    principalTable: "Calls",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LocationOrders_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_LocationOrders_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Calls_LocationId",
            table: "Calls",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_Calls_RepId_CapturedAtUtc",
            table: "Calls",
            columns: new[] { "RepId", "CapturedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_CallId",
            table: "LocationOrders",
            column: "CallId");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_LocationId",
            table: "LocationOrders",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_RepId_CapturedAtUtc",
            table: "LocationOrders",
            columns: new[] { "RepId", "CapturedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LocationOrders");

        migrationBuilder.DropTable(
            name: "Calls");
    }
}
