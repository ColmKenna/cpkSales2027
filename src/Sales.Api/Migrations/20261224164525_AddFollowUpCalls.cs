using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261224164525_AddFollowUpCalls : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "FollowUpOfId",
            table: "Calls",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Calls_FollowUpOfId",
            table: "Calls",
            column: "FollowUpOfId");

        migrationBuilder.AddForeignKey(
            name: "FK_Calls_Calls_FollowUpOfId",
            table: "Calls",
            column: "FollowUpOfId",
            principalTable: "Calls",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Calls_Calls_FollowUpOfId",
            table: "Calls");

        migrationBuilder.DropIndex(
            name: "IX_Calls_FollowUpOfId",
            table: "Calls");

        migrationBuilder.DropColumn(
            name: "FollowUpOfId",
            table: "Calls");
    }
}
