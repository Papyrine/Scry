namespace Scry;

/// <summary>
/// An <see cref="IScryUsageStore"/> in this process's memory: for a test run, which exports what its
/// tests sent, and for a single server whose usage is read while it runs.
/// </summary>
/// <remarks>
/// Written to as each request is answered, so what <see cref="Read()"/> and <see cref="Export"/> give is
/// everything answered by then. Lost when the process ends. One instance handed to several servers is a
/// store they share, which is how a suite that starts many gathers what all of them were sent.
/// </remarks>
public sealed class ScryMemoryUsageStore :
    IScryUsageStore
{
    static ScryClientUsageOptions defaults = new();

    internal UsageTable Table { get; } = new();

    /// <inheritdoc />
    public Task<IReadOnlyCollection<string>> SaveDescription(ScryIntrospection description, string? release, Cancel cancel) =>
        Task.FromResult(AddClient(description, release));

    /// <inheritdoc />
    public Task Merge(IReadOnlyList<ScryUsageEntries> entries, ScryUsageLimits limits, Cancel cancel)
    {
        Table.Merge(entries, limits);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<ScryClientUsage> Read(Cancel cancel) =>
        Task.FromResult(Table.Read());

    /// <summary>Everything kept.</summary>
    public ScryClientUsage Read() =>
        Table.Read();

    /// <summary>
    /// Makes a client version known by hand, so that what it sent can be added with
    /// <see cref="Add(QueryRequest, Date?)"/>: to check requests that were kept some other way, such as
    /// in an audit trail, or beside the tests of an earlier release.
    /// </summary>
    /// <param name="description">The server's description of the model that client was generated from.</param>
    /// <param name="release">What people call it.</param>
    public IReadOnlyCollection<string> AddClient(ScryIntrospection description, string? release = null) =>
        Table.Know(description.SchemaStamp, description, release);

    /// <summary>
    /// Adds a query, under the client its <see cref="QueryRequest.Stamp"/> names. One that names none, or
    /// one <see cref="AddClient"/> was not given, is not kept.
    /// </summary>
    /// <param name="request">The query. Its values are not kept.</param>
    /// <param name="day">The day it was sent, where that is known.</param>
    public void Add(QueryRequest request, Date? day = null) =>
        Add(request.Stamp, UsageForm.Of(request), day);

    /// <summary>Adds a command, as <see cref="Add(QueryRequest, Date?)"/> adds a query.</summary>
    public void Add(CommandRequest request, Date? day = null) =>
        Add(request.Stamp, UsageForm.Of(request), day);

    void Add(string? stamp, UsageForm form, Date? day)
    {
        if (stamp is not null)
        {
            Table.Add(stamp, form, new(day, day, Count: 1), defaults.Limits, defaults.MaxEntryLength);
        }
    }

    // begin-snippet: usageStoreExport
    /// <summary>
    /// Writes what a test run sent into the file at <paramref name="path"/>. It takes the place of what
    /// the file held for the same releases, and every other release in the file is left as it was.
    /// </summary>
    /// <remarks>
    /// Days and counts are left out. They would say when the tests ran, and change the file each time
    /// they did. For a run of the whole suite: a run of some of its tests would take the place of
    /// everything the rest of them send.
    /// </remarks>
    public void Export(string path)
        // end-snippet
    {
        List<ScryUsageClient> recorded =
        [
            .. Read().Clients
                .Where(_ => _.Shapes.Count > 0 || _.Incomplete)
                .Select(Undated)
        ];
        if (recorded.Count == 0)
        {
            return;
        }

        var releases = recorded.Select(_ => _.Release).ToHashSet();
        IReadOnlyList<ScryUsageClient> others = [];
        if (File.Exists(path))
        {
            others = ScryClientUsage.Load(path).Clients;
        }

        new ScryClientUsage([.. others.Where(_ => !releases.Contains(_.Release)), .. recorded]).Save(path);
    }

    static ScryUsageClient Undated(ScryUsageClient client) =>
        client with
        {
            Shapes =
            [
                .. client.Shapes.Select(_ => _ with
                {
                    Seen = default,
                    Conditions = [.. _.Conditions.Select(condition => condition with {Seen = default})]
                })
            ]
        };
}
