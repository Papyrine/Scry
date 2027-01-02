namespace Scry;

/// <summary>When something was sent, and how often.</summary>
/// <param name="First">The day it was first seen, in UTC. Null where no day was kept.</param>
/// <param name="Last">The day it was last seen, in UTC. Null where no day was kept.</param>
/// <param name="Count">
/// How many times it was sent. A live query's runs, and a command answered pending, are seen and not
/// counted.
/// </param>
/// <remarks>
/// Days and no finer: a time would say more about people than about clients. A test run's export keeps
/// neither days nor counts, or the file would change each time the tests ran.
/// </remarks>
public readonly record struct ScryUsageSeen(Date? First, Date? Last, long Count)
{
    /// <summary>
    /// The two together: the earliest first day, the latest last day, and the sum of the counts. Where
    /// one of them has no day neither has the two together, since what has no day is never too old.
    /// </summary>
    public ScryUsageSeen And(ScryUsageSeen other) =>
        new(
            Of(First, other.First, earliest: true),
            Of(Last, other.Last, earliest: false),
            Count + other.Count);

    // Whether it was seen on or after a day. What has no day was not left out for being old.
    internal bool Since(Date? day) =>
        day is not { } from ||
        Last is not { } last ||
        last >= from;

    static Date? Of(Date? left, Date? right, bool earliest)
    {
        if (left is not { } one ||
            right is not { } other)
        {
            return null;
        }

        return one < other == earliest ? one : other;
    }
}
