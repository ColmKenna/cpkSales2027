using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261230224459_IndexOrdersWaitingForGoods : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_Id",
            table: "LocationOrders",
            column: "Id",
            filter: "State = 3 AND Despatched <> 2")
            .Annotation("SqlServer:Include", new[] { "AcceptedAtUtc", "SubmittedAtUtc", "CapturedAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_Id",
            table: "LocationOrders");
    }
}
