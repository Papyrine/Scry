using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <summary>
/// Change tracking on every table, so that a host that may not read the server's state is still
/// told that something was written.
/// </summary>
public partial class _20261231050859_ChangesTrackedInEveryTable : Migration
{
    // Every table there is at this migration. A table a later migration makes is tracked by that
    // migration, and MigrationTests.EveryTableIsTracked fails until it is.
    static readonly string[] tables =
    [
        "ClaimDocuments",
        "ClaimNotes",
        "Claims",
        "CoverTypes",
        "Delegations",
        "DeskFreezes",
        "Parties",
        "Payments",
        "Policies",
        "Policyholders",
        "Regions",
        "RepairJobs",
        "SigningKeys",
        "Staff",
        "Suppliers"
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: brindleChangeTracking
        // A cached answer is confirmed, and a held query run again, by a marker read from the
        // database. Where a host may read the server's state the marker is where the transaction
        // log ends, which any write moves. A host signed in as an identity of its own, with a place
        // in this database and none on the server, may not, and the marker is then the change
        // tracking version beside the last row version. Until this migration that pair moved for
        // one table, Claims, the only one with a row version: a note written to a claim left every
        // cached answer confirmed.
        foreach (var table in tables)
        {
            migrationBuilder.Sql($"ALTER TABLE [{table}] ENABLE CHANGE_TRACKING WITH (TRACK_COLUMNS_UPDATED = OFF)");
        }
        // end-snippet
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The migration before this one cannot turn the database's tracking off while any table in
        // it is tracked.
        foreach (var table in tables)
        {
            migrationBuilder.Sql($"ALTER TABLE [{table}] DISABLE CHANGE_TRACKING");
        }
    }
}
