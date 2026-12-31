using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Brindle.Database.Migrations;

/// <inheritdoc />
public partial class _20261225072848_WorkloadWithoutAClock : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: brindleViewChange
        // The view counted overdue claims by reading SYSDATETIMEOFFSET(), so what it said depended on
        // when it was asked, and a page shown at one moment disagreed with the view read at the next.
        // The count is now a query that is handed the moment it means. The scaffolder writes nothing
        // for a view, so both directions are by hand: a view's columns are changed by making it again.
        migrationBuilder.Sql(
            """
            CREATE OR ALTER VIEW [RegionWorkload] AS
            SELECT
                r.[Name] AS [Region],
                ISNULL(COUNT(c.[Id]), 0) AS [Open],
                ISNULL(SUM(CASE WHEN c.[Id] IS NOT NULL AND c.[AdjusterId] IS NULL THEN 1 ELSE 0 END), 0) AS [Unassigned],
                ISNULL(CAST(SUM(c.[Reserve]) AS decimal(18, 2)), 0) AS [Reserve]
            FROM [Regions] r
            LEFT JOIN [Claims] c
                ON c.[RegionId] = r.[Id]
                AND c.[Archived] = 0
                AND c.[Status] IN (0, 1, 2)
            GROUP BY r.[Name]
            """);
        // end-snippet
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE OR ALTER VIEW [RegionWorkload] AS
            SELECT
                r.[Name] AS [Region],
                ISNULL(COUNT(c.[Id]), 0) AS [Open],
                ISNULL(SUM(CASE WHEN c.[Id] IS NOT NULL AND c.[AdjusterId] IS NULL THEN 1 ELSE 0 END), 0) AS [Unassigned],
                ISNULL(SUM(CASE WHEN c.[DueAt] < SYSDATETIMEOFFSET() THEN 1 ELSE 0 END), 0) AS [Overdue],
                ISNULL(CAST(SUM(c.[Reserve]) AS decimal(18, 2)), 0) AS [Reserve]
            FROM [Regions] r
            LEFT JOIN [Claims] c
                ON c.[RegionId] = r.[Id]
                AND c.[Archived] = 0
                AND c.[Status] IN (0, 1, 2)
            GROUP BY r.[Name]
            """);
    }
}
