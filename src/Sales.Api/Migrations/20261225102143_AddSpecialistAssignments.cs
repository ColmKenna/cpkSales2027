using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261225102143_AddSpecialistAssignments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SpecialistAssignments",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                AssignedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                AssignedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                EndedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                EndedById = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_BIN2")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SpecialistAssignments", x => x.Id);
                table.ForeignKey(
                    name: "FK_SpecialistAssignments_Reps_RepId",
                    column: x => x.RepId,
                    principalTable: "Reps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "SpecialistScopeGroups",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AssignmentId = table.Column<int>(type: "int", nullable: false),
                CustomerId = table.Column<int>(type: "int", nullable: true),
                RegionId = table.Column<int>(type: "int", nullable: true),
                CountyId = table.Column<int>(type: "int", nullable: true),
                TownId = table.Column<int>(type: "int", nullable: true),
                BrandId = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SpecialistScopeGroups", x => x.Id);
                table.CheckConstraint("CK_SpecialistScopeGroups_OneArea", "(CASE WHEN RegionId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN CountyId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN TownId IS NULL THEN 0 ELSE 1 END) <= 1");
                table.ForeignKey(
                    name: "FK_SpecialistScopeGroups_Brands_BrandId",
                    column: x => x.BrandId,
                    principalTable: "Brands",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SpecialistScopeGroups_Counties_CountyId",
                    column: x => x.CountyId,
                    principalTable: "Counties",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SpecialistScopeGroups_Customers_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Customers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SpecialistScopeGroups_Regions_RegionId",
                    column: x => x.RegionId,
                    principalTable: "Regions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SpecialistScopeGroups_SpecialistAssignments_AssignmentId",
                    column: x => x.AssignmentId,
                    principalTable: "SpecialistAssignments",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_SpecialistScopeGroups_Towns_TownId",
                    column: x => x.TownId,
                    principalTable: "Towns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "SpecialistScopeProfiles",
            columns: table => new
            {
                GroupId = table.Column<int>(type: "int", nullable: false),
                ProfileId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SpecialistScopeProfiles", x => new { x.GroupId, x.ProfileId });
                table.ForeignKey(
                    name: "FK_SpecialistScopeProfiles_LocationProfiles_ProfileId",
                    column: x => x.ProfileId,
                    principalTable: "LocationProfiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SpecialistScopeProfiles_SpecialistScopeGroups_GroupId",
                    column: x => x.GroupId,
                    principalTable: "SpecialistScopeGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistAssignments_RepId",
            table: "SpecialistAssignments",
            column: "RepId");

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistScopeGroups_AssignmentId",
            table: "SpecialistScopeGroups",
            column: "AssignmentId");

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistScopeGroups_BrandId",
            table: "SpecialistScopeGroups",
            column: "BrandId");

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistScopeGroups_CountyId",
            table: "SpecialistScopeGroups",
            column: "CountyId");

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistScopeGroups_CustomerId",
            table: "SpecialistScopeGroups",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistScopeGroups_RegionId",
            table: "SpecialistScopeGroups",
            column: "RegionId");

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistScopeGroups_TownId",
            table: "SpecialistScopeGroups",
            column: "TownId");

        migrationBuilder.CreateIndex(
            name: "IX_SpecialistScopeProfiles_ProfileId",
            table: "SpecialistScopeProfiles",
            column: "ProfileId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "SpecialistScopeProfiles");

        migrationBuilder.DropTable(
            name: "SpecialistScopeGroups");

        migrationBuilder.DropTable(
            name: "SpecialistAssignments");
    }
}
