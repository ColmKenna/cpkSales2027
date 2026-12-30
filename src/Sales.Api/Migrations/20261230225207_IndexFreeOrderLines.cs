using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261230225207_IndexFreeOrderLines : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_LocationOrderLines_GivenOn",
            table: "LocationOrderLines",
            column: "GivenOn",
            filter: "IsFree = 1")
            .Annotation("SqlServer:Include", new[] { "Quantity" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrderLines_GivenOn",
            table: "LocationOrderLines");
    }
}
