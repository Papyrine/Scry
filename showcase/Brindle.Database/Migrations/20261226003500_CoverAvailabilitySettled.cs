using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <summary>
/// The middle step of replacing <c>CoverTypes.Retired</c> with <c>Availability</c>. The release
/// before added the new column and filled it; this one fills it again, for any row written since
/// by a node that had never heard of it. It changes no table, and the old columns stay.
/// </summary>
public partial class _20261226003500_CoverAvailabilitySettled : Migration
{
    // begin-snippet: brindleMigrateStep
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        // While the release before rolled out, a node of the one before that could still write a
        // cover: Retired filled, Availability left at its default. No such node is left by the
        // time this runs, so this is the last time the two columns can disagree.
        migrationBuilder.Sql("update CoverTypes set Availability = 2 where Retired = 1 and Availability = 0");

    // Retired and DefaultExcess are not dropped here. The nodes of the release before are still
    // running when this does, and they read both. The drop is the next release's.
    // end-snippet

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Nothing to take back: the rows this settled are as the release before would have them.
    }
}
