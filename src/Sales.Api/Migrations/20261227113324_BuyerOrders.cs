using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261227113324_BuyerOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "RepId",
            table: "LocationOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2",
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200,
            oldCollation: "Latin1_General_100_BIN2");

        migrationBuilder.CreateIndex(
            name: "IX_LocationOrders_CustomerContactId_LocationId",
            table: "LocationOrders",
            columns: new[] { "CustomerContactId", "LocationId" },
            unique: true,
            filter: "CustomerContactId IS NOT NULL AND State = 1");

        migrationBuilder.AddCheckConstraint(
            name: "CK_LocationOrders_Taker",
            table: "LocationOrders",
            sql: "(RepId IS NULL AND CustomerContactId IS NOT NULL) OR (RepId IS NOT NULL AND CustomerContactId IS NULL)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_LocationOrders_CustomerContactId_LocationId",
            table: "LocationOrders");

        migrationBuilder.DropCheckConstraint(
            name: "CK_LocationOrders_Taker",
            table: "LocationOrders");

        migrationBuilder.AlterColumn<string>(
            name: "RepId",
            table: "LocationOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: false,
            defaultValue: "",
            collation: "Latin1_General_100_BIN2",
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200,
            oldNullable: true,
            oldCollation: "Latin1_General_100_BIN2");
    }
}
