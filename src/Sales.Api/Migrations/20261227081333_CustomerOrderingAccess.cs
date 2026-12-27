using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class _20261227081333_CustomerOrderingAccess : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CustomerAccesses",
            columns: table => new
            {
                ContactId = table.Column<int>(type: "int", nullable: false),
                LocationId = table.Column<int>(type: "int", nullable: false),
                Email = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                RequestedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                RequestedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                State = table.Column<int>(type: "int", nullable: false),
                DecisionReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                InvitationHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                EmailSent = table.Column<bool>(type: "bit", nullable: false),
                Revision = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerAccesses", x => x.ContactId);
                table.ForeignKey(
                    name: "FK_CustomerAccesses_Contacts_ContactId",
                    column: x => x.ContactId,
                    principalTable: "Contacts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CustomerAccesses_Locations_LocationId",
                    column: x => x.LocationId,
                    principalTable: "Locations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerAccesses_LocationId",
            table: "CustomerAccesses",
            column: "LocationId");

        migrationBuilder.CreateIndex(
            name: "IX_CustomerAccesses_State_RequestedBy",
            table: "CustomerAccesses",
            columns: new[] { "State", "RequestedBy" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CustomerAccesses");
    }
}
