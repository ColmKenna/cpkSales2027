using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226100740_AddProspectDetails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Prospects_LeadId",
            table: "Prospects");

        migrationBuilder.AlterColumn<int>(
            name: "LeadId",
            table: "Prospects",
            type: "int",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "int");

        migrationBuilder.AddColumn<double>(
            name: "AccuracyMetres",
            table: "Prospects",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Latitude",
            table: "Prospects",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Longitude",
            table: "Prospects",
            type: "float",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "DuplicateMatches",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProspectId = table.Column<int>(type: "int", nullable: false),
                LocationId = table.Column<int>(type: "int", nullable: true),
                EarlierProspectId = table.Column<int>(type: "int", nullable: true),
                FoundAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DuplicateMatches", x => x.Id);
                table.CheckConstraint("CK_DuplicateMatches_OneKind", "(LocationId IS NULL AND EarlierProspectId IS NOT NULL) OR (LocationId IS NOT NULL AND EarlierProspectId IS NULL)");
                table.ForeignKey(
                    name: "FK_DuplicateMatches_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DuplicateMatches_Prospects_EarlierProspectId",
                    column: x => x.EarlierProspectId,
                    principalTable: "Prospects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DuplicateMatches_Prospects_ProspectId",
                    column: x => x.ProspectId,
                    principalTable: "Prospects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ProspectSellingNotes",
            columns: table => new
            {
                ProspectId = table.Column<int>(type: "int", nullable: false),
                Number = table.Column<int>(type: "int", nullable: false),
                Text = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                Link = table.Column<int>(type: "int", nullable: false),
                CategoryId = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProspectSellingNotes", x => new { x.ProspectId, x.Number });
                table.ForeignKey(
                    name: "FK_ProspectSellingNotes_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ProspectSellingNotes_Prospects_ProspectId",
                    column: x => x.ProspectId,
                    principalTable: "Prospects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProspectSusceptibilityRatings",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProspectId = table.Column<int>(type: "int", nullable: false),
                Susceptibility = table.Column<int>(type: "int", nullable: false),
                Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                RatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProspectSusceptibilityRatings", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProspectSusceptibilityRatings_Prospects_ProspectId",
                    column: x => x.ProspectId,
                    principalTable: "Prospects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProspectSellingNoteProducts",
            columns: table => new
            {
                ProspectId = table.Column<int>(type: "int", nullable: false),
                NoteNumber = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProspectSellingNoteProducts", x => new { x.ProspectId, x.NoteNumber, x.ProductId });
                table.ForeignKey(
                    name: "FK_ProspectSellingNoteProducts_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ProspectSellingNoteProducts_ProspectSellingNotes_ProspectId_NoteNumber",
                    columns: x => new { x.ProspectId, x.NoteNumber },
                    principalTable: "ProspectSellingNotes",
                    principalColumns: new[] { "ProspectId", "Number" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_LeadId",
            table: "Prospects",
            column: "LeadId",
            unique: true,
            filter: "[LeadId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_DuplicateMatches_EarlierProspectId",
            table: "DuplicateMatches",
            column: "EarlierProspectId");

        migrationBuilder.CreateIndex(
            name: "IX_DuplicateMatches_LocationId",
            table: "DuplicateMatches",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_DuplicateMatches_ProspectId",
            table: "DuplicateMatches",
            column: "ProspectId");

        migrationBuilder.CreateIndex(
            name: "IX_ProspectSellingNoteProducts_ProductId",
            table: "ProspectSellingNoteProducts",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProspectSellingNotes_CategoryId",
            table: "ProspectSellingNotes",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_ProspectSusceptibilityRatings_ProspectId",
            table: "ProspectSusceptibilityRatings",
            column: "ProspectId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DuplicateMatches");

        migrationBuilder.DropTable(
            name: "ProspectSellingNoteProducts");

        migrationBuilder.DropTable(
            name: "ProspectSusceptibilityRatings");

        migrationBuilder.DropTable(
            name: "ProspectSellingNotes");

        migrationBuilder.DropIndex(
            name: "IX_Prospects_LeadId",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "AccuracyMetres",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "Latitude",
            table: "Prospects");

        migrationBuilder.DropColumn(
            name: "Longitude",
            table: "Prospects");

        migrationBuilder.AlterColumn<int>(
            name: "LeadId",
            table: "Prospects",
            type: "int",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "int",
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Prospects_LeadId",
            table: "Prospects",
            column: "LeadId",
            unique: true);
    }
}
