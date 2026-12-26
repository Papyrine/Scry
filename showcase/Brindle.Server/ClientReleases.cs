using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

/// <summary>
/// Which release each request was written by. Every request a generated client sends carries the
/// stamp of the contract it was generated from, so a node can count its callers by release without
/// asking them anything. This is how "is anyone still on v1?" is answered before something v1
/// reads is taken away: the counter for that release goes quiet, and stays quiet.
/// </summary>
/// <remarks>
/// A stamp is a claim, and nothing is decided by it. A client can send any stamp it likes, and all
/// it changes is which line of a chart it is counted on.
/// </remarks>
// begin-snippet: brindleClientReleases
sealed partial class ClientReleases(ILogger<ClientReleases> log, IServiceProvider services) :
    IScryAuditor
{
    public const string MeterName = "Brindle.Contract";

    /// <summary>
    /// The stamp of every contract released before the one this node serves. A line is added when
    /// a release ships, and a test holds each to the description kept in <c>contracts/</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Released { get; } = new Dictionary<string, string>
    {
        ["QdHjUGNYKqEfmzLb"] = "v1",
        ["ufnqBIAlOP6PmCFk"] = "v2"
    };

    static readonly Meter meter = new(MeterName);
    static readonly Counter<long> requests = meter.CreateCounter<long>(
        "brindle.clients.requests",
        description: "Requests, by the contract release of the client that sent them.");

    readonly ConcurrentDictionary<string, long> asked = new();
    string? serving;

    /// <summary>How many requests this node has had from each release since it started.</summary>
    public IReadOnlyDictionary<string, long> Asked => asked;

    public void Record(ScryAuditEntry entry)
    {
        var stamp = entry switch
        {
            {Request: { } request} => request.Stamp,
            {Batch.Queries: [var first, ..]} => first.Stamp,
            {Command: { } command} => command.Stamp,
            _ => null
        };
        if (stamp is null)
        {
            // Written by hand, or by an agent: no generated client, so no release.
            return;
        }

        // Resolved on first use. The processor is built with its auditors, so it cannot be handed
        // to one.
        serving ??= services.GetRequiredService<ScryProcessor>().SchemaStamp;
        var release = stamp == serving ? "current" : Released.GetValueOrDefault(stamp, "unknown");
        requests.Add(1, new KeyValuePair<string, object?>("release", release));
        if (asked.AddOrUpdate(release, 1, (_, count) => count + 1) == 1 &&
            release != "current")
        {
            Behind(log, release, stamp);
        }
    }

    [LoggerMessage(LogLevel.Information, "A client built against contract {Release} (stamp {Stamp}) is asking this node")]
    static partial void Behind(ILogger log, string release, string stamp);
}
// end-snippet
