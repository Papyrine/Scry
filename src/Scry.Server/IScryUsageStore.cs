namespace Scry;

/// <summary>
/// Keeps what each client version has sent, for <see cref="ScryProcessor.CheckClients"/> to read. See
/// <see cref="ScryOptions.UseClientUsage(Action{ScryClientUsageOptions}?)"/>.
/// </summary>
/// <remarks>
/// Called in the background, every few minutes and as the host stops, and never while a request waits.
/// A call that throws is counted in a metric and made again the next time, with what it did not write
/// kept until then.
/// </remarks>
// begin-snippet: usageStoreInterface
public interface IScryUsageStore
{
    /// <summary>
    /// Keeps a server's description of itself under its stamp, with the label it was served under, and
    /// returns the stamp of every description kept with its label. A stamp already kept stays as it is.
    /// </summary>
    Task<IReadOnlyDictionary<string, string?>> SaveDescription(ScryIntrospection description, string? release, Cancel cancel);

    /// <summary>
    /// Adds to what is kept: the earliest first day, the latest last day, the largest numbers and the
    /// sum of the counts, so that nodes can write in any order. Then forgets what is older than
    /// <see cref="ScryUsageLimits.KeepFrom"/>. There is one entry to a stamp and one shape to a query,
    /// and an entry whose stamp is not kept is left out.
    /// </summary>
    Task Merge(IReadOnlyList<ScryUsageEntries> entries, ScryUsageLimits limits, Cancel cancel);

    /// <summary>Everything kept.</summary>
    Task<ScryClientUsage> Read(Cancel cancel);
}
// end-snippet
