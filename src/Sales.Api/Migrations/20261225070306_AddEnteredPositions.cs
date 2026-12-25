using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225070306_AddEnteredPositions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "RepId",
            table: "LocationPositions",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2",
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200,
            oldCollation: "Latin1_General_100_BIN2");

        migrationBuilder.AlterColumn<double>(
            name: "AccuracyMetres",
            table: "LocationPositions",
            type: "float",
            nullable: true,
            oldClrType: typeof(double),
            oldType: "float");

        migrationBuilder.AddColumn<string>(
            name: "EnteredById",
            table: "LocationPositions",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Every position needs a rep again, and these have none.
        migrationBuilder.Sql("DELETE FROM LocationPositions WHERE RepId IS NULL");

        migrationBuilder.DropColumn(
            name: "EnteredById",
            table: "LocationPositions");

        migrationBuilder.AlterColumn<string>(
            name: "RepId",
            table: "LocationPositions",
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

        migrationBuilder.AlterColumn<double>(
            name: "AccuracyMetres",
            table: "LocationPositions",
            type: "float",
            nullable: false,
            defaultValue: 0.0,
            oldClrType: typeof(double),
            oldType: "float",
            oldNullable: true);
    }
}
