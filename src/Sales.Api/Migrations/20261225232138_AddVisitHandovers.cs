using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225232138_AddVisitHandovers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "InheritedFromId",
            table: "VisitDues",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<string>(
            name: "LeftWithId",
            table: "VisitDues",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_InheritedFromId",
            table: "VisitDues",
            column: "InheritedFromId");

        migrationBuilder.CreateIndex(
            name: "IX_VisitDues_LeftWithId",
            table: "VisitDues",
            column: "LeftWithId");

        migrationBuilder.AddForeignKey(
            name: "FK_VisitDues_Reps_InheritedFromId",
            table: "VisitDues",
            column: "InheritedFromId",
            principalTable: "Reps",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_VisitDues_Reps_LeftWithId",
            table: "VisitDues",
            column: "LeftWithId",
            principalTable: "Reps",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_VisitDues_Reps_InheritedFromId",
            table: "VisitDues");

        migrationBuilder.DropForeignKey(
            name: "FK_VisitDues_Reps_LeftWithId",
            table: "VisitDues");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_InheritedFromId",
            table: "VisitDues");

        migrationBuilder.DropIndex(
            name: "IX_VisitDues_LeftWithId",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "InheritedFromId",
            table: "VisitDues");

        migrationBuilder.DropColumn(
            name: "LeftWithId",
            table: "VisitDues");
    }
}
