using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <summary>
/// Indexes the dashboard's queries are answered from: the open claims by status and region with the
/// columns its figures add up, a claim's key with what a row policy reads of it, and notes and
/// payments by when they were made. Nothing a release before reads is changed.
/// </summary>
public partial class _20261226103512_IndexesForTheDashboard : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Payments_ClaimId_ProposedAt",
            table: "Payments");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_ClaimId_ProposedAt",
            table: "Payments",
            columns: new[] { "ClaimId", "ProposedAt" })
            .Annotation("SqlServer:Include", new[] { "Status", "Amount" });

        migrationBuilder.CreateIndex(
            name: "IX_Payments_ProposedAt",
            table: "Payments",
            column: "ProposedAt")
            .Annotation("SqlServer:Include", new[] { "ClaimId" });

        migrationBuilder.CreateIndex(
            name: "IX_Claims_Id",
            table: "Claims",
            column: "Id",
            unique: true)
            .Annotation("SqlServer:Include", new[] { "Archived", "RegionId" });

        migrationBuilder.CreateIndex(
            name: "IX_Claims_Status_RegionId",
            table: "Claims",
            columns: new[] { "Status", "RegionId" })
            .Annotation("SqlServer:Include", new[] { "Archived", "LossType", "DueAt", "AdjusterId", "Reserve", "ClaimedAmount" });

        migrationBuilder.CreateIndex(
            name: "IX_ClaimNotes_WrittenAt",
            table: "ClaimNotes",
            column: "WrittenAt")
            .Annotation("SqlServer:Include", new[] { "ClaimId", "Privileged" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Payments_ClaimId_ProposedAt",
            table: "Payments");

        migrationBuilder.DropIndex(
            name: "IX_Payments_ProposedAt",
            table: "Payments");

        migrationBuilder.DropIndex(
            name: "IX_Claims_Id",
            table: "Claims");

        migrationBuilder.DropIndex(
            name: "IX_Claims_Status_RegionId",
            table: "Claims");

        migrationBuilder.DropIndex(
            name: "IX_ClaimNotes_WrittenAt",
            table: "ClaimNotes");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_ClaimId_ProposedAt",
            table: "Payments",
            columns: new[] { "ClaimId", "ProposedAt" });
    }
}
