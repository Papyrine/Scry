namespace Brindle.Database;

/// <summary>How much data a seed writes.</summary>
public enum SeedSize
{
    /// <summary>A few dozen claims: something for every persona to see, and small enough to read in a snapshot.</summary>
    Tests,

    /// <summary>A desk's worth. What the running app shows.</summary>
    Demo,

    /// <summary>Enough rows for an index to matter.</summary>
    Benchmarks
}

/// <summary>
/// Brindle's starting data. The same size and the same clock write the same rows every time, down to
/// their keys, which is what lets a test compare an answer with a snapshot.
/// </summary>
public static class Seed
{
    /// <summary>The moment the tests seed as "now", so that what they read never moves with the calendar.</summary>
    public static readonly DateTimeOffset ReferenceTime = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Writes the data, unless the database already holds some. Claims are dated back from
    /// <paramref name="now"/>, so a database seeded today has work that is due this week.
    /// </summary>
    /// <returns>False where the database was left as it was found.</returns>
    public static async Task<bool> Run(ClaimsContext context, DateTimeOffset now, SeedSize size, Cancel cancel = default)
    {
        if (await context.Regions.AnyAsync(cancel))
        {
            return false;
        }

        var seeder = new Seeder(context, now, size);
        await seeder.Run(cancel);
        return true;
    }

    /// <summary>
    /// Puts the data back as it started: empties every table the seed writes and writes them again,
    /// dated back from <paramref name="now"/>. For a deployment anyone can reach, each night, so that
    /// whatever its visitors wrote that day is gone by the next.
    /// </summary>
    /// <remarks>
    /// One transaction, so nobody reading meanwhile finds a desk with nothing on it, and a failure
    /// half way leaves yesterday's data. The keys are counted from the start again, so the rows come
    /// out with the keys they had: somebody signed in across it is still who their cookie says, since
    /// a sign-in holds its person's key. The keys sign-ins are protected with are not the seed's
    /// and are left alone, for the same reason.
    /// </remarks>
    // begin-snippet: brindleSeedAgain
    public static async Task Again(ClaimsContext context, DateTimeOffset now, SeedSize size, Cancel cancel = default)
    {
        var tables = context.Model.GetEntityTypes()
            .Where(_ => _.ClrType != typeof(SigningKey) && _.GetTableName() is not null)
            .Select(_ => $"[{_.GetSchema() ?? "dbo"}].[{_.GetTableName()}]")
            .Distinct()
            .ToList();

        await using var transaction = await context.Database.BeginTransactionAsync(cancel);

        // No order of deleting suits every foreign key, so they are not checked while the tables
        // empty, and are checked again, every row, once each table is.
        var sql = new StringBuilder();
        foreach (var table in tables)
        {
            sql.AppendLine($"alter table {table} nocheck constraint all;");
        }

        foreach (var table in tables)
        {
            sql.AppendLine($"delete from {table};");

            // A table that has never held a row gives its first row the number it is set back to,
            // and any other the number after it.
            sql.AppendLine(
                $"""
                 if exists (
                     select 1 from sys.identity_columns
                     where object_id = object_id('{table}') and last_value is not null)
                   dbcc checkident('{table}', reseed, 0) with no_infomsgs;
                 """);
        }

        foreach (var table in tables)
        {
            sql.AppendLine($"alter table {table} with check check constraint all;");
        }

        await context.Database.ExecuteSqlRawAsync(sql.ToString(), cancel);

        var seeder = new Seeder(context, now, size);
        await seeder.Run(cancel);
        await transaction.CommitAsync(cancel);
    }
    // end-snippet
}
