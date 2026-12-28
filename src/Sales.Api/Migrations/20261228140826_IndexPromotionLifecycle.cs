using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228140826_IndexPromotionLifecycle : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Promotions_EndedAtUtc_Id",
            table: "Promotions",
            columns: new[] { "EndedAtUtc", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_EndsOn_Id",
            table: "Promotions",
            columns: new[] { "EndsOn", "Id" },
            filter: "EndedAtUtc IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_StartsOn_EndsOn",
            table: "Promotions",
            columns: new[] { "StartsOn", "EndsOn" },
            filter: "EndedAtUtc IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Promotions_EndedAtUtc_Id",
            table: "Promotions");

        migrationBuilder.DropIndex(
            name: "IX_Promotions_EndsOn_Id",
            table: "Promotions");

        migrationBuilder.DropIndex(
            name: "IX_Promotions_StartsOn_EndsOn",
            table: "Promotions");
    }
}
