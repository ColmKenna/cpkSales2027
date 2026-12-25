using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225164508_AddPromotionReach : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "EndsOn",
            table: "Promotions",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "StartsOn",
            table: "Promotions",
            type: "date",
            nullable: true);

        // Until now a promotion counted from the moment it was created. The days are those in Ireland.
        migrationBuilder.Sql(
            """
            EXEC(N'UPDATE Promotions
            SET StartsOn = CAST(CreatedAtUtc AT TIME ZONE ''UTC'' AT TIME ZONE ''GMT Standard Time'' AS date)');
            """);

        migrationBuilder.AlterColumn<DateOnly>(
            name: "StartsOn",
            table: "Promotions",
            type: "date",
            nullable: false,
            oldClrType: typeof(DateOnly),
            oldType: "date",
            oldNullable: true);

        migrationBuilder.CreateTable(
            name: "PromotionCustomers",
            columns: table => new
            {
                PromotionId = table.Column<int>(type: "int", nullable: false),
                CustomerId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PromotionCustomers", x => new { x.PromotionId, x.CustomerId });
                table.ForeignKey(
                    name: "FK_PromotionCustomers_Customers_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Customers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PromotionCustomers_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PromotionPriceTiers",
            columns: table => new
            {
                PromotionId = table.Column<int>(type: "int", nullable: false),
                TierId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PromotionPriceTiers", x => new { x.PromotionId, x.TierId });
                table.ForeignKey(
                    name: "FK_PromotionPriceTiers_PriceTiers_TierId",
                    column: x => x.TierId,
                    principalTable: "PriceTiers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PromotionPriceTiers_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "CK_Promotions_Period",
            table: "Promotions",
            sql: "EndsOn IS NULL OR EndsOn >= StartsOn");

        migrationBuilder.CreateIndex(
            name: "IX_PromotionCustomers_CustomerId",
            table: "PromotionCustomers",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_PromotionPriceTiers_TierId",
            table: "PromotionPriceTiers",
            column: "TierId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PromotionCustomers");

        migrationBuilder.DropTable(
            name: "PromotionPriceTiers");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Promotions_Period",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "EndsOn",
            table: "Promotions");

        migrationBuilder.DropColumn(
            name: "StartsOn",
            table: "Promotions");
    }
}
