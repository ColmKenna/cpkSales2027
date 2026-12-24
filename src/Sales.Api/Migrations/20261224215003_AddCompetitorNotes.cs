using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224215003_AddCompetitorNotes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CompetitorNotes",
            columns: table => new
            {
                CallId = table.Column<int>(type: "int", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                Text = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                Link = table.Column<int>(type: "int", nullable: false),
                CategoryId = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CompetitorNotes", x => new { x.CallId, x.Number });
                table.ForeignKey(
                    name: "FK_CompetitorNotes_Calls_CallId",
                    column: x => x.CallId,
                    principalTable: "Calls",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CompetitorNotes_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CompetitorNoteProducts",
            columns: table => new
            {
                CallId = table.Column<int>(type: "int", nullable: false),
                NoteNumber = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CompetitorNoteProducts", x => new { x.CallId, x.NoteNumber, x.ProductId });
                table.ForeignKey(
                    name: "FK_CompetitorNoteProducts_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CompetitorNoteProducts_CompetitorNotes_CallId_NoteNumber",
                    columns: x => new { x.CallId, x.NoteNumber },
                    principalTable: "CompetitorNotes",
                    principalColumns: new[] { "CallId", "Number" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CompetitorNoteProducts_ProductId",
            table: "CompetitorNoteProducts",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_CompetitorNotes_CategoryId",
            table: "CompetitorNotes",
            column: "CategoryId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CompetitorNoteProducts");

        migrationBuilder.DropTable(
            name: "CompetitorNotes");
    }
}
