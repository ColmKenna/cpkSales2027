using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228080247_AddBranchOrderHandovers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BranchOrderHandovers",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SnapshotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                MasterLocationId = table.Column<int>(type: "int", nullable: false),
                CapturedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                Changes = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BranchOrderHandovers", x => x.Id);
                table.ForeignKey(
                    name: "FK_BranchOrderHandovers_Locations_MasterLocationId",
                    column: x => x.MasterLocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BranchOrderHandovers_RepSnapshots_SnapshotId",
                    column: x => x.SnapshotId,
                    principalTable: "RepSnapshots",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BranchOrderHandovers_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BranchOrderHandovers_MasterLocationId",
            table: "BranchOrderHandovers",
            column: "MasterLocationId");

        migrationBuilder.CreateIndex(
            name: "IX_BranchOrderHandovers_RepId_SubmissionId",
            table: "BranchOrderHandovers",
            columns: new[] { "RepId", "SubmissionId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BranchOrderHandovers_SnapshotId",
            table: "BranchOrderHandovers",
            column: "SnapshotId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BranchOrderHandovers");
    }
}
