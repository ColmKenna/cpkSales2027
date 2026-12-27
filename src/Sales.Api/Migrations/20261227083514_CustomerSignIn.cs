using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261227083514_CustomerSignIn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Failures",
            table: "CustomerAccesses",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "LockedUntilUtc",
            table: "CustomerAccesses",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PasswordHash",
            table: "CustomerAccesses",
            type: "nvarchar(512)",
            maxLength: 512,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "RenewalRequested",
            table: "CustomerAccesses",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "SessionEndsUtc",
            table: "CustomerAccesses",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SessionHash",
            table: "CustomerAccesses",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_CustomerAccesses_SessionHash",
            table: "CustomerAccesses",
            column: "SessionHash");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CustomerAccesses_SessionHash",
            table: "CustomerAccesses");

        migrationBuilder.DropColumn(
            name: "Failures",
            table: "CustomerAccesses");

        migrationBuilder.DropColumn(
            name: "LockedUntilUtc",
            table: "CustomerAccesses");

        migrationBuilder.DropColumn(
            name: "PasswordHash",
            table: "CustomerAccesses");

        migrationBuilder.DropColumn(
            name: "RenewalRequested",
            table: "CustomerAccesses");

        migrationBuilder.DropColumn(
            name: "SessionEndsUtc",
            table: "CustomerAccesses");

        migrationBuilder.DropColumn(
            name: "SessionHash",
            table: "CustomerAccesses");
    }
}
