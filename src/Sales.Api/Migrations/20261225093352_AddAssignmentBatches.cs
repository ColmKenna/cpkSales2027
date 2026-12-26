using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225093352_AddAssignmentBatches : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "BatchId",
            table: "TerritoryAssignments",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AssignmentBatches",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                FromRepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                ToRepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                CreatedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AssignmentBatches", x => x.Id);
                table.ForeignKey(
                    name: "FK_AssignmentBatches_Reps_FromRepId",
                    column: x => x.FromRepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AssignmentBatches_Reps_ToRepId",
                    column: x => x.ToRepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TerritoryAssignments_BatchId",
            table: "TerritoryAssignments",
            column: "BatchId");

        migrationBuilder.CreateIndex(
            name: "IX_AssignmentBatches_FromRepId",
            table: "AssignmentBatches",
            column: "FromRepId");

        migrationBuilder.CreateIndex(
            name: "IX_AssignmentBatches_ToRepId",
            table: "AssignmentBatches",
            column: "ToRepId");

        migrationBuilder.AddForeignKey(
            name: "FK_TerritoryAssignments_AssignmentBatches_BatchId",
            table: "TerritoryAssignments",
            column: "BatchId",
            principalTable: "AssignmentBatches",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_TerritoryAssignments_AssignmentBatches_BatchId",
            table: "TerritoryAssignments");

        migrationBuilder.DropTable(
            name: "AssignmentBatches");

        migrationBuilder.DropIndex(
            name: "IX_TerritoryAssignments_BatchId",
            table: "TerritoryAssignments");

        migrationBuilder.DropColumn(
            name: "BatchId",
            table: "TerritoryAssignments");
    }
}
