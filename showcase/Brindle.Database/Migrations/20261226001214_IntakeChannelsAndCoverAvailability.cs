using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <inheritdoc />
public partial class _20261226001214_IntakeChannelsAndCoverAvailability : Migration
{
    // Expand, and nothing else: two columns, each with a default, so a node of the release before,
    // which names neither in an insert, goes on writing rows while the deployment rolls. Nothing
    // is renamed or dropped. The three renames in this release are the contract's alone.
    // begin-snippet: brindleExpandMigration
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Availability",
            table: "CoverTypes",
            type: "int",
            nullable: false,
            defaultValue: 0);

        // The new column says what the old one said, for every row there already is. Run again
        // by the release after, for a row a node of this one's predecessor wrote while the
        // deployment rolled: such a node fills Retired and has never heard of Availability.
        migrationBuilder.Sql("update CoverTypes set Availability = 2 where Retired = 1 and Availability = 0");

        migrationBuilder.AddColumn<int>(
            name: "Channel",
            table: "Claims",
            type: "int",
            nullable: false,
            defaultValue: 0);
    }

    // end-snippet

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Availability",
            table: "CoverTypes");

        migrationBuilder.DropColumn(
            name: "Channel",
            table: "Claims");
    }
}
