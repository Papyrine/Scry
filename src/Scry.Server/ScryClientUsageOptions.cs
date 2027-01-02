namespace Scry;

/// <summary>
/// Settings for client usage: the label this server's own clients are kept under, and how much is kept.
/// Passed to <see cref="ScryOptions.UseClientUsage(Action{ScryClientUsageOptions}?)"/>.
/// </summary>
public sealed class ScryClientUsageOptions
{
    /// <summary>
    /// What people call the release this server is part of, such as <c>2027.1</c>. Clients generated from
    /// this server's model are reported under it. Null by default, where they are reported under their
    /// stamp.
    /// </summary>
    /// <remarks>
    /// Several releases can have one model, and so one stamp. A store keeps the first label a stamp was
    /// served under.
    /// </remarks>
    public string? Release { get; set; }

    /// <summary>The most shapes kept of one client version. Default 2,000.</summary>
    public int MaxShapes { get; set; } = 2_000;

    /// <summary>The most conditions kept of one shape. Default 200.</summary>
    public int MaxConditions { get; set; } = 200;

    /// <summary>The most characters one shape, or one condition, may be. Default 16 KB.</summary>
    public int MaxEntryLength { get; set; } = 16 * 1024;

    /// <summary>
    /// The most characters kept of one client version, its shapes and conditions together. Default 8 MB.
    /// </summary>
    /// <remarks>
    /// What bounds the memory a caller can make the server use. The other three limits together allow
    /// some six gigabytes.
    /// </remarks>
    public int MaxClientLength { get; set; } = 8 * 1024 * 1024;

    /// <summary>
    /// How long something is kept after it was last sent. Default 400 days, so that a yearly report is
    /// still there a year later.
    /// </summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(400);

    /// <summary>
    /// How often what was recorded is written to the store. Default five minutes. A process that ends
    /// without stopping loses what it had not written. One that nobody has asked anything of leaves the
    /// store alone, but for once a day to forget what is past <see cref="Retention"/>.
    /// </summary>
    /// <remarks>
    /// A <see cref="ScryMemoryUsageStore"/> is written to as each request is answered, and this is only
    /// how often the day is looked at.
    /// </remarks>
    public TimeSpan WriteInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>What the day is told by. The system's clock by default; a test's otherwise.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    internal IScryUsageStore? Store { get; set; }

    internal Func<IServiceProvider, IScryUsageStore>? StoreFactory { get; set; }

    internal IScryUsageStore Build(IServiceProvider services) =>
        Store ??
        StoreFactory?.Invoke(services) ??
        new ScryMemoryUsageStore();

    internal Date Today => Date.FromDateTime(Clock.GetUtcNow().UtcDateTime);

    internal ScryUsageLimits Limits => new(MaxShapes, MaxConditions, MaxClientLength, KeepFrom: null);

    internal ScryUsageLimits LimitsAndRetention
    {
        get
        {
            var from = Today.DayNumber - (int) Math.Min(Retention.TotalDays, int.MaxValue);
            return Limits with
            {
                KeepFrom = Date.FromDayNumber(Math.Max(from, 0))
            };
        }
    }

    internal void Validate()
    {
        AtLeastOne(MaxShapes, nameof(MaxShapes), "how many shapes of one client version are kept");
        AtLeastOne(MaxConditions, nameof(MaxConditions), "how many conditions of one shape are kept");
        AtLeastOne(MaxEntryLength, nameof(MaxEntryLength), "how long one shape may be");
        AtLeastOne(MaxClientLength, nameof(MaxClientLength), "how much of one client version is kept");

        if (Retention < TimeSpan.FromDays(1))
        {
            throw new ArgumentException($"{nameof(ScryClientUsageOptions)}.{nameof(Retention)} is how long something is kept after it was last sent, and is counted in days, so has to be at least one.");
        }

        if (WriteInterval <= TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(ScryClientUsageOptions)}.{nameof(WriteInterval)} is how often what was recorded is written to the store, and has to be more than zero.");
        }
    }

    static void AtLeastOne(int value, string name, string what)
    {
        if (value < 1)
        {
            throw new ArgumentException($"{nameof(ScryClientUsageOptions)}.{name} is {what}, and has to be at least one.");
        }
    }
}
