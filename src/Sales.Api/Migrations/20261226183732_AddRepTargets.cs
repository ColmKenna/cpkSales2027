using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226183732_AddRepTargets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RepTargets",
            columns: table => new
            {
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                PeriodKind = table.Column<int>(type: "int", nullable: false),
                Year = table.Column<int>(type: "int", nullable: false),
                PeriodNumber = table.Column<int>(type: "int", nullable: false),
                ValueTarget = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                UnitsTarget = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: true),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RepTargets", x => new { x.RepId, x.PeriodKind, x.Year, x.PeriodNumber });
                table.CheckConstraint("CK_RepTargets_HasTarget", "ValueTarget IS NOT NULL OR UnitsTarget IS NOT NULL");
                table.CheckConstraint("CK_RepTargets_Period", "(PeriodKind = 1 AND PeriodNumber >= 1 AND PeriodNumber <= 4) OR (PeriodKind = 2 AND PeriodNumber >= 1 AND PeriodNumber <= 12)");
                table.CheckConstraint("CK_RepTargets_Positive", "(ValueTarget IS NULL OR ValueTarget > 0) AND (UnitsTarget IS NULL OR UnitsTarget > 0)");
                table.CheckConstraint("CK_RepTargets_Year", "Year >= 2000 AND Year <= 2100");
                table.ForeignKey(
                    name: "FK_RepTargets_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RepTargets_PeriodKind_Year_PeriodNumber",
            table: "RepTargets",
            columns: new[] { "PeriodKind", "Year", "PeriodNumber" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RepTargets");
    }
}
