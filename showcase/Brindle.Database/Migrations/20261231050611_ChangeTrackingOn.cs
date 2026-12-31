using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <summary>
/// Change tracking, turned on for the database. The migration after this one turns it on for every
/// table, and says what it is for.
/// </summary>
public partial class _20261231050611_ChangeTrackingOn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A database's own setting cannot be changed inside a transaction, so this is a migration
        // with nothing else in it: one that stopped here would have nothing half done. It asks
        // first, so that a database somebody turned tracking on for by hand is left as it is.
        migrationBuilder.Sql(
            """
            IF NOT EXISTS (SELECT 1 FROM sys.change_tracking_databases WHERE [database_id] = DB_ID())
                ALTER DATABASE CURRENT SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 2 DAYS, AUTO_CLEANUP = ON)
            """,
            suppressTransaction: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF EXISTS (SELECT 1 FROM sys.change_tracking_databases WHERE [database_id] = DB_ID())
                ALTER DATABASE CURRENT SET CHANGE_TRACKING = OFF
            """,
            suppressTransaction: true);
    }
}
