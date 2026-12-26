using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <summary>
/// The two board indexes given what their readers ask first, whether a claim is archived and its
/// stage, so that the top of the board does not open every closed claim to pass it by.
/// </summary>
public partial class _20261226105455_BoardIndexesThatKnowTheArchive : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Claims_DueAt_Id",
            table: "Claims");

        migrationBuilder.DropIndex(
            name: "IX_Claims_RegionId_Status_DueAt_Id",
            table: "Claims");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_DueAt_Id",
            table: "Claims",
            columns: new[] { "DueAt", "Id" })
            .Annotation("SqlServer:Include", new[] { "Archived", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_Claims_RegionId_Status_DueAt_Id",
            table: "Claims",
            columns: new[] { "RegionId", "Status", "DueAt", "Id" })
            .Annotation("SqlServer:Include", new[] { "Archived" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Claims_DueAt_Id",
            table: "Claims");

        migrationBuilder.DropIndex(
            name: "IX_Claims_RegionId_Status_DueAt_Id",
            table: "Claims");

        migrationBuilder.CreateIndex(
            name: "IX_Claims_DueAt_Id",
            table: "Claims",
            columns: new[] { "DueAt", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_Claims_RegionId_Status_DueAt_Id",
            table: "Claims",
            columns: new[] { "RegionId", "Status", "DueAt", "Id" });
    }
}
