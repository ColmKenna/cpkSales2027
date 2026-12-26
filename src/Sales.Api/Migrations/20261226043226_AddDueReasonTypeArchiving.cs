using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226043226_AddDueReasonTypeArchiving : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsArchived",
            table: "DueReasonTypes",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "NormalizedName",
            table: "DueReasonTypes",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: false,
            defaultValue: "",
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.UpdateData(
            table: "DueReasonTypes",
            keyColumn: "Id",
            keyValue: 1,
            columns: new[] { "IsArchived", "NormalizedName" },
            values: new object[] { false, "ORDER DEADLINE" });

        migrationBuilder.UpdateData(
            table: "DueReasonTypes",
            keyColumn: "Id",
            keyValue: 2,
            columns: new[] { "IsArchived", "NormalizedName" },
            values: new object[] { false, "RANGE LAUNCH" });

        migrationBuilder.UpdateData(
            table: "DueReasonTypes",
            keyColumn: "Id",
            keyValue: 3,
            columns: new[] { "IsArchived", "NormalizedName" },
            values: new object[] { false, "PROMOTION" });

        migrationBuilder.UpdateData(
            table: "DueReasonTypes",
            keyColumn: "Id",
            keyValue: 4,
            columns: new[] { "IsArchived", "NormalizedName" },
            values: new object[] { false, "PROBLEM TO SOLVE" });

        migrationBuilder.CreateIndex(
            name: "IX_DueReasonTypes_NormalizedName",
            table: "DueReasonTypes",
            column: "NormalizedName",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_DueReasonTypes_NormalizedName",
            table: "DueReasonTypes");

        migrationBuilder.DropColumn(
            name: "IsArchived",
            table: "DueReasonTypes");

        migrationBuilder.DropColumn(
            name: "NormalizedName",
            table: "DueReasonTypes");
    }
}
