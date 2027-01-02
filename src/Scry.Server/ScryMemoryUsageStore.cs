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

    // Whether any of this came out of another store, and so from whoever asked that one's server.
    volatile bool carriedIn;

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, string?>> SaveDescription(ScryIntrospection description, string? release, Cancel cancel) =>
        Task.FromResult(Table.Know(description.SchemaStamp, description, release));

    /// <inheritdoc />
    public Task Merge(IReadOnlyList<ScryUsageEntries> entries, ScryUsageLimits limits, Cancel cancel)
    {
        // A server that records into this writes to the table itself, and asks here only for the
        // forgetting. So entries are what another store held, or a file of it.
        if (entries.Count > 0)
        {
            carriedIn = true;
        }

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
    public void AddClient(ScryIntrospection description, string? release = null) =>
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
                .Where(_ => _.WasSeen)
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

    // begin-snippet: usageStoreExportTrusted
    /// <summary>
    /// Writes the queries a test of a client sent into the list of trusted queries at
    /// <paramref name="path"/>, which <see cref="ScryTrustedQueryOptions.Load"/> has a server answer. It
    /// takes the place of what the list held for the same release, and every other release in it is left
    /// as it was. Returns what that changed, a line to each query and filter, and nothing where the list
    /// already said the same: so a test that expects nothing fails once when a query changes, and leaves
    /// a file to be read and committed.
    /// </summary>
    /// <remarks>
    /// For a store that one test fed by asking everything the client asks, and not for one that a whole
    /// suite did: a query a test wrote for its own purposes is then answered to anybody. One that was
    /// given what another store holds, with <see cref="Merge"/>, is refused: that is how what a running
    /// server was sent would get here.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The store holds no query, was given what another store holds, or left something out because a
    /// limit was reached.
    /// </exception>
    /// <exception cref="InvalidDataException">There is a file there, and it is not a list of trusted queries.</exception>
    public string ExportTrusted(string path)
        // end-snippet
    {
        if (carriedIn)
        {
            throw new InvalidOperationException("This store was given what another one holds, which is whatever anybody sent the servers that record into it, and a list of trusted queries is answered to anybody who asks. Write it from a store that a test of the client fed itself, by asking everything the client asks.");
        }

        var clients = Read().Clients;
        if (clients.FirstOrDefault(_ => _.Incomplete) is { } incomplete)
        {
            throw new InvalidOperationException($"'{incomplete.Name}' sent more than this store was let keep, so a list of trusted queries made from it would refuse what was left out. Raise the limits of {nameof(ScryClientUsageOptions)}, and record it again.");
        }

        List<TrustedRelease> recorded =
        [
            .. clients
                .GroupBy(_ => _.Release)
                .Select(_ => new TrustedRelease(_.Key, Asked(_)))
                .Where(_ => _.Queries.Count > 0)
        ];
        if (recorded.Count == 0)
        {
            throw new InvalidOperationException("This store holds no query, so there is no list of trusted queries to write. Ask the queries first, of a server that records into this store.");
        }

        IReadOnlyList<TrustedRelease> before = [];
        if (File.Exists(path))
        {
            before = TrustedFile.Load(path);
        }

        var releases = recorded.Select(_ => _.Release).ToHashSet();
        List<TrustedRelease> after = [.. before.Where(_ => !releases.Contains(_.Release)), .. recorded];
        TrustedFile.Save(path, after);
        return TrustedFile.Compare(before, after);
    }

    // One release can be several models, each with a stamp of its own. Which one a query was sent to
    // is in the query, and nothing else of them is kept: not when, how often or how much was asked,
    // none of which the list is compared by.
    static IReadOnlyList<ScryUsageShape> Asked(IEnumerable<ScryUsageClient> clients) =>
    [
        .. clients
            .SelectMany(_ => _.Shapes)
            .Where(_ => _.Kind == ScryUsageKind.Query)
            .GroupBy(_ => _.Shape, StringComparer.Ordinal)
            .Select(_ => new ScryUsageShape(ScryUsageKind.Query, _.Key, default)
            {
                Conditions =
                [
                    .. _.SelectMany(shape => shape.Conditions)
                        .Select(condition => condition.Condition)
                        .Distinct(StringComparer.Ordinal)
                        .Select(condition => new ScryUsageCondition(condition, default))
                ]
            })
    ];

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
