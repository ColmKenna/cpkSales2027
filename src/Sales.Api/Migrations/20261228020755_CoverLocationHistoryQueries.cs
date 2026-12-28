using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261228020755_CoverLocationHistoryQueries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_LocationId",
            table: "LocationOrders");

        migrationBuilder.DropIndex(
            name: "IX_Calls_LocationId",
            table: "Calls");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_LocationId_CapturedAtUtc_Id",
            table: "LocationOrders",
            columns: new[] { "LocationId", "CapturedAtUtc", "Id" })
            .Annotation("SqlServer:Include", new[] { "CallId", "State", "Despatched", "RepId", "OrderedById", "CustomerContactId" });

        migrationBuilder.CreateIndex(
            name: "IX_Calls_LocationId_CapturedAtUtc_Id",
            table: "Calls",
            columns: new[] { "LocationId", "CapturedAtUtc", "Id" })
            .Annotation("SqlServer:Include", new[] { "Channel", "FollowUpOfId", "RepId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_LocationId_CapturedAtUtc_Id",
            table: "LocationOrders");

        migrationBuilder.DropIndex(
            name: "IX_Calls_LocationId_CapturedAtUtc_Id",
            table: "Calls");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_LocationId",
            table: "LocationOrders",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_Calls_LocationId",
            table: "Calls",
            column: "LocationId");
    }
}
