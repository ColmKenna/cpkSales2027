using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226084312_AddLeads : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Leads",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Source = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ActionableFrom = table.Column<DateOnly>(type: "date", nullable: true),
                CapturedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Leads", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Leads_RepId_SubmissionId",
            table: "Leads",
            columns: new[] { "RepId", "SubmissionId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Leads");
    }
}
