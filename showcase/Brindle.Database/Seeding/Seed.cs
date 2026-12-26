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
}
