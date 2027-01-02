namespace Scry;

/// <summary>
/// Settings for trusted queries: which lists this server answers, and whether one that is on none of
/// them is refused or only reported. Passed to
/// <see cref="ScryOptions.UseTrustedQueries(Action{ScryTrustedQueryOptions})"/>.
/// </summary>
public sealed class ScryTrustedQueryOptions
{
    internal List<string> Paths { get; } = [];

    /// <summary>
    /// Answers the queries of the list at <paramref name="path"/>, which
    /// <see cref="ScryMemoryUsageStore.ExportTrusted"/> wrote: those of every release in it. Called once
    /// for each client that has a file of its own, whose queries are then all answered.
    /// </summary>
    /// <param name="path">
    /// The file, read once as the server starts. A path that is not a full one is taken from the
    /// process's working folder, which a deployed server may not have been started in.
    /// </param>
    /// <remarks>
    /// A file that is missing, cannot be read, holds no query or is not such a list stops the server from
    /// starting, and so does one saying that a release of it is incomplete.
    /// </remarks>
    public void Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Paths.Add(path);
    }

    /// <summary>
    /// Answers a query that is on no list as though it were, and says so in the audit entry, the metric
    /// and the trace. For finding what a list lacks before it is enforced, and for writing a new query.
    /// False by default, where such a query is refused.
    /// </summary>
    public bool ReportOnly { get; set; }

    internal void Validate()
    {
        if (Paths.Count == 0)
        {
            throw new ArgumentException($"{nameof(ScryOptions.UseTrustedQueries)} was given no list, so every query would be refused. Name the file {nameof(ScryMemoryUsageStore)}.{nameof(ScryMemoryUsageStore.ExportTrusted)} wrote, with {nameof(Load)}.");
        }
    }
}
