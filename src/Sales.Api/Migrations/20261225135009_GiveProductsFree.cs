using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225135009_GiveProductsFree : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines");

        migrationBuilder.DropPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines");

        migrationBuilder.AddColumn<int>(
            name: "FreePerMonth",
            table: "Reps",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "FreeRevision",
            table: "Reps",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "IsFree",
            table: "NotSuppliedLines",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsFree",
            table: "LocationOrderLines",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateOnly>(
            name: "GivenOn",
            table: "LocationOrderLines",
            type: "date",
            nullable: true);

        migrationBuilder.AddPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines",
            columns: new[] { "OrderId", "ProductId", "IsFree" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines",
            columns: new[] { "OrderId", "ProductId", "IsFree" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines");

        migrationBuilder.DropPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "FreePerMonth",
            table: "Reps");

        migrationBuilder.DropColumn(
            name: "FreeRevision",
            table: "Reps");

        migrationBuilder.DropColumn(
            name: "IsFree",
            table: "NotSuppliedLines");

        migrationBuilder.DropColumn(
            name: "IsFree",
            table: "LocationOrderLines");

        migrationBuilder.DropColumn(
            name: "GivenOn",
            table: "LocationOrderLines");

        migrationBuilder.AddPrimaryKey(
            name: "PK_NotSuppliedLines",
            table: "NotSuppliedLines",
            columns: new[] { "OrderId", "ProductId" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_LocationOrderLines",
            table: "LocationOrderLines",
            columns: new[] { "OrderId", "ProductId" });
    }
}
