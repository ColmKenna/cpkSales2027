using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261227122413_BuyerBranchOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_MultiBranchOrders_MasterLocationId_RepId",
            table: "MultiBranchOrders");

        migrationBuilder.AlterColumn<string>(
            name: "RepId",
            table: "MultiBranchOrders",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2",
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200,
            oldCollation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<int>(
            name: "CustomerContactId",
            table: "MultiBranchOrders",
            type: "int",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "BuyerStartRanges",
            columns: table => new
            {
                ContactId = table.Column<int>(type: "int", nullable: false),
                MasterLocationId = table.Column<int>(type: "int", nullable: false),
                RangeId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuyerStartRanges", x => new { x.ContactId, x.MasterLocationId });
                table.ForeignKey(
                    name: "FK_BuyerStartRanges_Contacts_ContactId",
                    column: x => x.ContactId,
                    principalTable: "Contacts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BuyerStartRanges_Locations_MasterLocationId",
                    column: x => x.MasterLocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BuyerStartRanges_ProductRanges_RangeId",
                    column: x => x.RangeId,
                    principalTable: "ProductRanges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrders_CustomerContactId",
            table: "MultiBranchOrders",
            column: "CustomerContactId");

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrders_MasterLocationId_CustomerContactId",
            table: "MultiBranchOrders",
            columns: new[] { "MasterLocationId", "CustomerContactId" },
            unique: true,
            filter: "CustomerContactId IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrders_MasterLocationId_RepId",
            table: "MultiBranchOrders",
            columns: new[] { "MasterLocationId", "RepId" },
            unique: true,
            filter: "RepId IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "CK_MultiBranchOrders_Taker",
            table: "MultiBranchOrders",
            sql: "(RepId IS NULL AND CustomerContactId IS NOT NULL) OR (RepId IS NOT NULL AND CustomerContactId IS NULL)");

        migrationBuilder.CreateIndex(
            name: "IX_BuyerStartRanges_MasterLocationId",
            table: "BuyerStartRanges",
            column: "MasterLocationId");

        migrationBuilder.CreateIndex(
            name: "IX_BuyerStartRanges_RangeId",
            table: "BuyerStartRanges",
            column: "RangeId");

        migrationBuilder.AddForeignKey(
            name: "FK_MultiBranchOrders_Contacts_CustomerContactId",
            table: "MultiBranchOrders",
            column: "CustomerContactId",
            principalTable: "Contacts",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_MultiBranchOrders_Contacts_CustomerContactId",
            table: "MultiBranchOrders");

        migrationBuilder.DropTable(
            name: "BuyerStartRanges");

        migrationBuilder.DropIndex(
            name: "IX_MultiBranchOrders_CustomerContactId",
            table: "MultiBranchOrders");

        migrationBuilder.DropIndex(
            name: "IX_MultiBranchOrders_MasterLocationId_CustomerContactId",
            table: "MultiBranchOrders");

        migrationBuilder.DropIndex(
            name: "IX_MultiBranchOrders_MasterLocationId_RepId",
            table: "MultiBranchOrders");

        migrationBuilder.DropCheckConstraint(
            name: "CK_MultiBranchOrders_Taker",
            table: "MultiBranchOrders");

        migrationBuilder.DropColumn(
            name: "CustomerContactId",
            table: "MultiBranchOrders");

        migrationBuilder.AlterColumn<string>(
            name: "RepId",
            table: "MultiBranchOrders",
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

        migrationBuilder.CreateIndex(
            name: "IX_MultiBranchOrders_MasterLocationId_RepId",
            table: "MultiBranchOrders",
            columns: new[] { "MasterLocationId", "RepId" },
            unique: true);
    }
}
