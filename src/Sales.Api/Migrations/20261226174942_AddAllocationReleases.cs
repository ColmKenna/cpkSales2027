using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226174942_AddAllocationReleases : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AllocationReleases",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Unit = table.Column<int>(type: "int", nullable: false),
                ReleasedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ReleasedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AllocationReleases", x => x.Id);
                table.ForeignKey(
                    name: "FK_AllocationReleases_CatalogItems_ProductId",
                    column: x => x.ProductId,
                    principalTable: "CatalogItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AllocationReleaseLines",
            columns: table => new
            {
                ReleaseId = table.Column<int>(type: "int", nullable: false),
                OrderId = table.Column<int>(type: "int", nullable: false),
                ReleasedQuantity = table.Column<decimal>(type: "decimal(12,3)", precision: 12, scale: 3, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AllocationReleaseLines", x => new { x.ReleaseId, x.OrderId });
                table.CheckConstraint("CK_AllocationReleaseLines_NonNegative", "ReleasedQuantity >= 0");
                table.ForeignKey(
                    name: "FK_AllocationReleaseLines_AllocationReleases_ReleaseId",
                    column: x => x.ReleaseId,
                    principalTable: "AllocationReleases",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AllocationReleaseLines_LocationOrders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "LocationOrders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AllocationReleaseLines_OrderId",
            table: "AllocationReleaseLines",
            column: "OrderId");

        migrationBuilder.CreateIndex(
            name: "IX_AllocationReleases_ProductId_SubmissionId",
            table: "AllocationReleases",
            columns: new[] { "ProductId", "SubmissionId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AllocationReleaseLines");

        migrationBuilder.DropTable(
            name: "AllocationReleases");
    }
}
