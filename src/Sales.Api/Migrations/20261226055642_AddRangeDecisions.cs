using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261226055642_AddRangeDecisions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DecidedById",
            table: "RangeProposals",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true,
            collation: "Latin1_General_100_BIN2");

        migrationBuilder.AddColumn<bool>(
            name: "IsConfirmed",
            table: "ProposedRangeChanges",
            type: "bit",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RejectionReason",
            table: "ProposedRangeChanges",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DecidedById",
            table: "RangeProposals");

        migrationBuilder.DropColumn(
            name: "IsConfirmed",
            table: "ProposedRangeChanges");

        migrationBuilder.DropColumn(
            name: "RejectionReason",
            table: "ProposedRangeChanges");
    }
}
