using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225104530_AddManagedAreas : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ManagedAreas",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ManagerId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                RegionId = table.Column<int>(type: "int", nullable: true),
                CountyId = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ManagedAreas", x => x.Id);
                table.CheckConstraint("CK_ManagedAreas_OnePlace", "(CASE WHEN RegionId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN CountyId IS NULL THEN 0 ELSE 1 END) = 1");
                table.ForeignKey(
                    name: "FK_ManagedAreas_Counties_CountyId",
                    column: x => x.CountyId,
                    principalTable: "Counties",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ManagedAreas_Regions_RegionId",
                    column: x => x.RegionId,
                    principalTable: "Regions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ManagedAreas_CountyId",
            table: "ManagedAreas",
            column: "CountyId");

        migrationBuilder.CreateIndex(
            name: "IX_ManagedAreas_ManagerId_CountyId",
            table: "ManagedAreas",
            columns: new[] { "ManagerId", "CountyId" },
            unique: true,
            filter: "CountyId IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ManagedAreas_ManagerId_RegionId",
            table: "ManagedAreas",
            columns: new[] { "ManagerId", "RegionId" },
            unique: true,
            filter: "RegionId IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ManagedAreas_RegionId",
            table: "ManagedAreas",
            column: "RegionId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ManagedAreas");
    }
}
