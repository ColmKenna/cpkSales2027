using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225120518_AddCustomerPriceTiers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CustomerPriceTiers",
            columns: table => new
            {
                CustomerId = table.Column<int>(type: "int", nullable: false),
                TierId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerPriceTiers", x => new { x.CustomerId, x.TierId });
                table.ForeignKey(
                    name: "FK_CustomerPriceTiers_Customers_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Customers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CustomerPriceTiers_PriceTiers_TierId",
                    column: x => x.TierId,
                    principalTable: "PriceTiers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerPriceTiers_TierId",
            table: "CustomerPriceTiers",
            column: "TierId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CustomerPriceTiers");
    }
}
