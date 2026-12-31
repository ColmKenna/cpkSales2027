using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261231214401_AddLocationAddresses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Address",
            table: "Locations",
            type: "nvarchar(300)",
            maxLength: 300,
            nullable: true);

        // A deployment script can be parsed before Locations has the new column.
        migrationBuilder.Sql("""
            EXEC(N'UPDATE l SET Address = p.Address
            FROM Locations AS l
            JOIN Prospects AS p ON p.LocationId = l.Id
            WHERE p.ConvertedAtUtc IS NOT NULL AND p.Address IS NOT NULL');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Address",
            table: "Locations");
    }
}
