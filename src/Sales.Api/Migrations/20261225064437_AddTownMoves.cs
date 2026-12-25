using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225064437_AddTownMoves : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsArchived",
            table: "Towns",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "TownMoves",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                TownId = table.Column<int>(type: "int", nullable: false),
                FromCountyId = table.Column<int>(type: "int", nullable: false),
                MovedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                MovedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TownMoves", x => x.Id);
                table.ForeignKey(
                    name: "FK_TownMoves_Counties_FromCountyId",
                    column: x => x.FromCountyId,
                    principalTable: "Counties",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TownMoves_Towns_TownId",
                    column: x => x.TownId,
                    principalTable: "Towns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TownMoves_FromCountyId",
            table: "TownMoves",
            column: "FromCountyId");

        migrationBuilder.CreateIndex(
            name: "IX_TownMoves_TownId",
            table: "TownMoves",
            column: "TownId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TownMoves");

        migrationBuilder.DropColumn(
            name: "IsArchived",
            table: "Towns");
    }
}
