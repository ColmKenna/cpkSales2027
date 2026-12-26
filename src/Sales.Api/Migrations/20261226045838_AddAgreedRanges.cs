using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226045838_AddAgreedRanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AgreedRanges",
            columns: table => new
            {
                MasterLocationId = table.Column<int>(type: "int", nullable: false),
                RangeId = table.Column<int>(type: "int", nullable: false),
                AgreedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgreedRanges", x => new { x.MasterLocationId, x.RangeId });
                table.ForeignKey(
                    name: "FK_AgreedRanges_Locations_MasterLocationId",
                    column: x => x.MasterLocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AgreedRanges_ProductRanges_RangeId",
                    column: x => x.RangeId,
                    principalTable: "ProductRanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "RangeProposals",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CallId = table.Column<int>(type: "int", nullable: false),
                DecidedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RangeProposals", x => x.Id);
                table.ForeignKey(
                    name: "FK_RangeProposals_Calls_CallId",
                    column: x => x.CallId,
                    principalTable: "Calls",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ProposedRangeChanges",
            columns: table => new
            {
                ProposalId = table.Column<int>(type: "int", nullable: false),
                RangeId = table.Column<int>(type: "int", nullable: false),
                Kind = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProposedRangeChanges", x => new { x.ProposalId, x.RangeId });
                table.ForeignKey(
                    name: "FK_ProposedRangeChanges_ProductRanges_RangeId",
                    column: x => x.RangeId,
                    principalTable: "ProductRanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ProposedRangeChanges_RangeProposals_ProposalId",
                    column: x => x.ProposalId,
                    principalTable: "RangeProposals",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AgreedRanges_RangeId",
            table: "AgreedRanges",
            column: "RangeId");

        migrationBuilder.CreateIndex(
            name: "IX_ProposedRangeChanges_RangeId",
            table: "ProposedRangeChanges",
            column: "RangeId");

        migrationBuilder.CreateIndex(
            name: "IX_RangeProposals_CallId",
            table: "RangeProposals",
            column: "CallId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AgreedRanges");

        migrationBuilder.DropTable(
            name: "ProposedRangeChanges");

        migrationBuilder.DropTable(
            name: "RangeProposals");
    }
}
