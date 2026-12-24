using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224144527_AddCallContent : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PitchNotes",
            table: "Calls",
            type: "nvarchar(2000)",
            maxLength: 2000,
            nullable: true);

        // A call that exists already gets an id of its own, because a rep's ids must differ.
        migrationBuilder.AddColumn<Guid>(
            name: "SubmissionId",
            table: "Calls",
            type: "uniqueidentifier",
            nullable: false,
            defaultValueSql: "NEWID()");

        migrationBuilder.CreateTable(
            name: "CallStockLines",
            columns: table => new
            {
                CallId = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Count = table.Column<int>(type: "int", nullable: true),
                IsLow = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CallStockLines", x => new { x.CallId, x.ProductId });
                table.ForeignKey(
                    name: "FK_CallStockLines_Calls_CallId",
                    column: x => x.CallId,
                    principalTable: "Calls",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CallStockLines_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Calls_RepId_SubmissionId",
            table: "Calls",
            columns: new[] { "RepId", "SubmissionId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CallStockLines_ProductId",
            table: "CallStockLines",
            column: "ProductId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CallStockLines");

        migrationBuilder.DropIndex(
            name: "IX_Calls_RepId_SubmissionId",
            table: "Calls");

        migrationBuilder.DropColumn(
            name: "PitchNotes",
            table: "Calls");

        migrationBuilder.DropColumn(
            name: "SubmissionId",
            table: "Calls");
    }
}
