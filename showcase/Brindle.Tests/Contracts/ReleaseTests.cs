using System.Text.Json;
using System.Text.Json.Nodes;
using Brindle.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

/// <summary>
/// The contract gate. Three files say what the release being built is: what its server says of
/// itself, what its clients send, and what it needs of the database. Each is held here to what the
/// code makes of it now, so a change to any is a difference somebody reads and accepts. And every
/// release still supported is replayed against the server as it now is. See docs/contracts.md.
/// </summary>
public class ReleaseTests
{
    static readonly Lazy<Task<IReadOnlyList<Asked>>> recorded = new(
        async () =>
        {
            await using var app = await BrindleApp.Start("Recording");
            return await Corpus.Record(app);
        });

    /// <summary>The description a client is generated from, stamp included: what a release is known by.</summary>
    [Test]
    public async Task WhatThisReleaseSaysOfItself()
    {
        var app = await SharedApp.Instance;
        var processor = app.Services.GetRequiredService<ScryProcessor>();

        var description = JsonNode.Parse(ScryJson.Serialize(processor.Describe()))!;
        await Releases.Approve("description.json", description.ToJsonString(Releases.Indented));
    }

    /// <summary>Every request the release's clients send. A query changed in the client changes this file.</summary>
    [Test]
    public async Task WhatThisReleasesClientsAsk() =>
        await Releases.Approve("requests.json", Corpus.Write(await recorded.Value));

    /// <summary>
    /// What the customer portal sends, which it snapshots for itself. Kept with the release, so
    /// that the portal customers still have open is replayed with the rest.
    /// </summary>
    [Test]
    public async Task WhatThisReleasesPortalAsks()
    {
        var snapshot = Path.Combine(Releases.Folder(), "..", "brindle-portal", "test", "requests.json");
        await Releases.Approve("portal.json", await File.ReadAllTextAsync(snapshot));
    }

    /// <summary>
    /// The tables and columns this release's nodes read and write. Kept so that the release after
    /// can be held to leaving them there: see <see cref="TheReleaseBeforeCanRunOnThisDatabase"/>.
    /// </summary>
    [Test]
    public async Task WhatThisReleaseNeedsOfTheDatabase()
    {
        var app = await SharedApp.Instance;
        await using var data = app.NewContext();
        await Releases.Approve("tables.json", JsonSerializer.Serialize(Tables.Mapped(data), Releases.Indented));
    }

    public static IEnumerable<int> Supported() =>
        Releases.Supported();

    /// <summary>
    /// The gate itself. Every request a supported release's clients send is sent again, to the
    /// server as it is now, and has to be answered. A request that is meant to be refused from now
    /// on is listed in that release's <c>refused.json</c> with the reason, and has to be refused:
    /// a break is either on that list or it is a mistake.
    /// </summary>
    // begin-snippet: brindleContractGate
    [Test]
    [MethodDataSource(nameof(Supported))]
    public async Task EveryReleasedClientIsStillAnswered(int release)
    {
        await using var app = await BrindleApp.Start($"Replay{release}");
        var meant = Refused(release, "refused.json");
        var desks = new Dictionary<string, Desk>();
        var broken = new List<string>();

        foreach (var asked in Corpus.Read(Releases.Read(release, "requests.json")))
        {
            if (!desks.TryGetValue(asked.As, out var desk))
            {
                desks[asked.As] = desk = await app.As(asked.As);
            }

            var name = $"{asked.As}: {asked.Name}";
            var refusal = await Corpus.Replay(desk, asked);
            if (refusal is null == meant.ContainsKey(name))
            {
                broken.Add(refusal is null ? $"{name}: listed as refused, and answered" : $"{name}: {refusal}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, broken)).IsEqualTo("");
    }
    // end-snippet

    /// <summary>The same for the portal, whose requests are a file of its own, all asked as a customer.</summary>
    [Test]
    [MethodDataSource(nameof(Supported))]
    public async Task EveryReleasedPortalIsStillAnswered(int release)
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("harriet");
        var meant = Refused(release, "portal-refused.json");
        var broken = new List<string>();

        foreach (var (name, request) in JsonNode.Parse(Releases.Read(release, "portal.json"))!.AsObject())
        {
            var refusal = await Corpus.Replay(desk, new(name, "harriet", "query", request));
            if (refusal is null == meant.ContainsKey(name))
            {
                broken.Add(refusal is null ? $"{name}: listed as refused, and answered" : $"{name}: {refusal}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, broken)).IsEqualTo("");
    }

    /// <summary>
    /// A deployment rolls: the migrator runs, and then the nodes are replaced one at a time, so
    /// for a while the release before runs on the database this one made. This holds a migration
    /// to leaving it everything it maps, and to adding nothing it could not write a row without.
    /// </summary>
    // begin-snippet: brindleRollingGate
    [Test]
    public async Task TheReleaseBeforeCanRunOnThisDatabase()
    {
        var app = await SharedApp.Instance;
        await using var data = app.NewContext();

        // The first release has none before it, and is held to itself.
        var release = Math.Max(Releases.Current - 1, 1);
        var before = JsonSerializer.Deserialize<List<Table>>(Releases.Read(release, "tables.json"), Releases.Indented)!;
        var now = await Tables.InDatabase(data);
        var problems = new List<string>();

        foreach (var table in before)
        {
            if (!now.TryGetValue(table.Name, out var columns))
            {
                problems.Add($"{table.Name} is gone, and v{release} reads it");
                continue;
            }

            foreach (var column in table.Columns)
            {
                if (!columns.TryGetValue(column.Name, out var found))
                {
                    problems.Add($"{table.Name}.{column.Name} is gone, and v{release} reads it");
                }
                else if (!table.View && found.Type != column.Type)
                {
                    problems.Add($"{table.Name}.{column.Name} was {column.Type} and is {found.Type}");
                }
            }

            // A column the release before has never heard of is one it leaves out of every insert.
            var mapped = table.Columns.Select(_ => _.Name).ToHashSet();
            problems.AddRange(
                columns
                    .Values
                    .Where(_ => !table.View && !mapped.Contains(_.Name) && !_.Fills)
                    .Select(_ => $"{table.Name}.{_.Name} is new, required and has no default: v{release} cannot insert"));
        }

        await Assert.That(string.Join(Environment.NewLine, problems)).IsEqualTo("");
    }
    // end-snippet

    static Dictionary<string, string> Refused(int release, string file) =>
        Releases.Has(release, file)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(Releases.Read(release, file))!
            : [];
}

/// <summary>A table or a view, and the columns of it a release maps.</summary>
public sealed record Table(string Name, bool View, IReadOnlyList<Column> Columns);

public sealed record Column(string Name, string Type);

/// <param name="Fills">Whether a row can be inserted without a value for it.</param>
public sealed record Found(string Name, string Type, bool Fills);

static class Tables
{
    /// <summary>What the model maps, from EF's own account of it.</summary>
    public static IReadOnlyList<Table> Mapped(ClaimsContext data) =>
    [
        .. data
            .Model
            .GetEntityTypes()
            .Select(_ => (Entity: _, Name: _.GetTableName() ?? _.GetViewName(), View: _.GetTableName() is null))
            .Where(_ => _.Name is not null)
            .GroupBy(_ => _.Name!)
            .OrderBy(_ => _.Key, StringComparer.Ordinal)
            .Select(_ => new Table(
                _.Key,
                _.First().View,
                [
                    .. _.SelectMany(mapped => mapped.Entity.GetFlattenedProperties())
                        .Select(property => new Column(property.GetColumnName(Store(_.Key, _.First().View))!, property.GetColumnType()))
                        .Distinct()
                        .OrderBy(column => column.Name, StringComparer.Ordinal)
                ]))
    ];

    static StoreObjectIdentifier Store(string name, bool view) =>
        view ? StoreObjectIdentifier.View(name) : StoreObjectIdentifier.Table(name);

    /// <summary>What is there, from the database's.</summary>
    public static async Task<Dictionary<string, Dictionary<string, Found>>> InDatabase(ClaimsContext data)
    {
        const string sql =
            """
            select
                o.name as [Table],
                c.name as [Column],
                case
                    when t.name in ('nvarchar', 'nchar') and c.max_length = -1 then t.name + '(max)'
                    when t.name in ('nvarchar', 'nchar') then t.name + '(' + cast(c.max_length / 2 as varchar(10)) + ')'
                    when t.name in ('varbinary', 'varchar') and c.max_length = -1 then t.name + '(max)'
                    when t.name in ('varbinary', 'varchar') then t.name + '(' + cast(c.max_length as varchar(10)) + ')'
                    when t.name = 'decimal' then 'decimal(' + cast(c.precision as varchar(10)) + ',' + cast(c.scale as varchar(10)) + ')'
                    when t.name = 'timestamp' then 'rowversion'
                    else t.name
                end as [Type],
                cast(case
                    when c.is_nullable = 1 or c.is_identity = 1 or c.is_computed = 1
                        or c.default_object_id <> 0 or t.name = 'timestamp' then 1
                    else 0
                end as bit) as [Fills]
            from sys.columns c
            join sys.objects o on o.object_id = c.object_id and o.type in ('U', 'V')
            join sys.types t on t.user_type_id = c.user_type_id
            """;

        var found = new Dictionary<string, Dictionary<string, Found>>();
        var connection = data.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!found.TryGetValue(reader.GetString(0), out var columns))
            {
                found[reader.GetString(0)] = columns = [];
            }

            columns[reader.GetString(1)] = new(reader.GetString(1), reader.GetString(2), reader.GetBoolean(3));
        }

        return found;
    }
}
