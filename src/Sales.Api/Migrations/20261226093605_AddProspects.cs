using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226093605_AddProspects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ConvertedAtUtc",
            table: "Leads",
            type: "datetime2",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Prospects",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                LeadId = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                TownId = table.Column<int>(type: "int", nullable: false),
                Notes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Prospects", x => x.Id);
                table.ForeignKey(
                    name: "FK_Prospects_Leads_LeadId",
                    column: x => x.LeadId,
                    principalTable: "Leads",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Prospects_Towns_TownId",
                    column: x => x.TownId,
                    principalTable: "Towns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_LeadId",
            table: "Prospects",
            column: "LeadId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_RepId_SubmissionId",
            table: "Prospects",
            columns: new[] { "RepId", "SubmissionId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_TownId",
            table: "Prospects",
            column: "TownId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Prospects");

        migrationBuilder.DropColumn(
            name: "ConvertedAtUtc",
            table: "Leads");
    }
}
