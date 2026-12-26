using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226035632_AddOneOffVisits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "OneOffVisitId",
            table: "Calls",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "VisitRequests",
            columns: table => new
            {
                VisitDueId = table.Column<int>(type: "int", nullable: false),
                Key = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                ReasonTypeId = table.Column<int>(type: "int", nullable: true),
                SuggestedOn = table.Column<DateOnly>(type: "date", nullable: true),
                Minutes = table.Column<int>(type: "int", nullable: true),
                CreatedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VisitRequests", x => x.VisitDueId);
                table.ForeignKey(
                    name: "FK_VisitRequests_DueReasonTypes_ReasonTypeId",
                    column: x => x.ReasonTypeId,
                    principalTable: "DueReasonTypes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_VisitRequests_VisitDues_VisitDueId",
                    column: x => x.VisitDueId,
                    principalTable: "VisitDues",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Calls_OneOffVisitId",
            table: "Calls",
            column: "OneOffVisitId");

        migrationBuilder.CreateIndex(
            name: "IX_VisitRequests_Key",
            table: "VisitRequests",
            column: "Key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_VisitRequests_ReasonTypeId",
            table: "VisitRequests",
            column: "ReasonTypeId");

        migrationBuilder.AddForeignKey(
            name: "FK_Calls_VisitDues_OneOffVisitId",
            table: "Calls",
            column: "OneOffVisitId",
            principalTable: "VisitDues",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Calls_VisitDues_OneOffVisitId",
            table: "Calls");

        migrationBuilder.DropTable(
            name: "VisitRequests");

        migrationBuilder.DropIndex(
            name: "IX_Calls_OneOffVisitId",
            table: "Calls");

        migrationBuilder.DropColumn(
            name: "OneOffVisitId",
            table: "Calls");
    }
}
