using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

/// <summary>
/// A whole set paged through by cursor and back, over keys that may be null, in a database that sorts
/// null first and in one that sorts it last. SQL Server is walked far more thoroughly in Scry.Tests:
/// it is here so that the walk itself is known to be right where there is no PostgreSQL to take it.
/// </summary>
/// <remarks>
/// The PostgreSQL half needs a server, as the mailbox's tests do: see <see cref="PostgresMailbox"/>. It
/// keeps its rows in a schema of its own in the same database, dropped once it is done.
/// </remarks>
[NotInParallel(nameof(PagingAcrossDatabasesTests))]
public class PagingAcrossDatabasesTests
{
    static string[] orderings =
    [
        "Rank", "-Rank",
        "Label", "-Label",
        "Token", "-Token",
        "Flag", "-Flag",
        "State", "-State",
        "Seen", "-Seen",
        "Nothing", "-Nothing",
        "Name", "-Name",
        "Rank,-Label", "-Rank,Label", "-Label,Flag,-Rank", "Nothing,-State,Name"
    ];

    [Test]
    public async Task NullsFirst()
    {
        await using var database = await SampleData.Instance.Build(nameof(PagingAcrossDatabasesTests));
        await using var context = Open(_ => _.UseSqlServer(database.ConnectionString));
        await Walk(context);
    }

    [Test]
    public async Task NullsLast()
    {
        var connection = await PostgresMailbox.Connection();
        await using var context = Open(_ => _.UseNpgsql(connection));
        try
        {
            await Walk(context);
        }
        finally
        {
            await using var dropping = new NpgsqlConnection(connection);
            await dropping.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{ReadingContext.Schema}\" CASCADE;", dropping);
            await drop.ExecuteNonQueryAsync();
        }
    }

    static async Task Walk(ReadingContext context)
    {
        await ((RelationalDatabaseCreator) context.GetService<IDatabaseCreator>()).CreateTablesAsync();
        context.Readings.AddRange(Reading.Make());
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var processor = ScryProcessor.Create<ReadingContext>(_ => _.MaxPageSize = 100);
        foreach (var ordering in orderings)
        {
            // The order itself, as this database has it, asked for with no paging.
            var all = Rows(processor.Execute(Request($"{ordering},Id"), context).Payload);
            foreach (var size in new[] {1, 5, 6})
            {
                var because = $"{ordering}, {size} at a time";
                var (forward, last) = Forward(processor, context, ordering, size);
                await Assert.That(forward).IsEquivalentTo(all, CollectionOrdering.Matching).Because(because);

                // The last page itself is where going back starts, and so is not read again.
                var back = Back(processor, context, ordering, size, last);
                await Assert.That(back).IsEquivalentTo(all, CollectionOrdering.Matching).Because($"{because}, back");
            }
        }
    }

    static (List<int> Rows, JsonElement Last) Forward(ScryProcessor processor, ReadingContext context, string ordering, int size)
    {
        var page = processor.Execute(Request(ordering, new PageOp(size)), context).Payload;
        var rows = Rows(page.GetProperty("items"));
        while (page.TryGetProperty("cursor", out var cursor))
        {
            page = processor.Execute(Request(ordering, new PageOp(size, cursor.GetString())), context).Payload;
            rows.AddRange(Rows(page.GetProperty("items")));
        }

        return (rows, page);
    }

    static List<int> Back(ScryProcessor processor, ReadingContext context, string ordering, int size, JsonElement page)
    {
        var rows = Rows(page.GetProperty("items"));
        while (page.TryGetProperty("previous", out var previous))
        {
            page = processor.Execute(Request(ordering, new PageOp(size, previous.GetString())), context).Payload;
            rows.InsertRange(0, Rows(page.GetProperty("items")));
        }

        return rows;
    }

    static List<int> Rows(JsonElement items) =>
        [.. items.EnumerateArray().Select(_ => _.GetProperty("id").GetInt32())];

    // An ordering as it would be written in a query string, a minus for a key that is descending.
    static QueryRequest Request(string ordering, params QueryOp[] terminal)
    {
        var pipeline = new List<QueryOp>();
        foreach (var key in ordering.Split(','))
        {
            var member = new MemberNode([key.TrimStart('-')]);
            var descending = key.StartsWith('-');
            pipeline.Add(pipeline.Count == 0 ? new OrderByOp(member, descending) : new ThenByOp(member, descending));
        }

        pipeline.Add(new SelectOp(new([new("Id", new NodeValue(new MemberNode(["Id"])))])));
        return QueryRequest.Create("Reading", [.. pipeline, .. terminal]);
    }

    static ReadingContext Open(Action<DbContextOptionsBuilder<ReadingContext>> configure)
    {
        var options = new DbContextOptionsBuilder<ReadingContext>();
        configure(options);
        return new(options.Options);
    }
}

public enum ReadingState
{
    Waiting,
    Taken,
    Checked
}

/// <summary>A row with a key of each kind a cursor seeks past differently, every one of which may be null.</summary>
[Queryable]
public class Reading
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? Rank { get; set; }
    public string? Label { get; set; }
    public Guid? Token { get; set; }
    public bool? Flag { get; set; }
    public ReadingState? State { get; set; }
    public DateTimeOffset? Seen { get; set; }
    public int? Nothing { get; set; }

    // Eighteen, each key with ties, with nulls among its values, and in no other key's order. Text in
    // both cases, which the two databases sort differently.
    public static List<Reading> Make()
    {
        string[] names = ["Pear", "pear", "fig", "Fig", "apple"];
        string?[] labels = ["banana", null, "Banana", "apple", null, "cherry", "Apple"];
        return
        [
            .. Enumerable.Range(1, 18).Select(_ => new Reading
            {
                Id = _ * 5 % 19,
                Name = names[_ % names.Length],
                Rank = _ % 5 == 0 ? null : _ % 4,
                Label = labels[_ % labels.Length],
                Token = _ % 4 == 0 ? null : new Guid(_ % 7 * 97, (short) (_ % 7), 0, 0, 0, 0, 0, 0, 0, 0, (byte) (200 - _ % 7)),
                Flag = _ % 3 == 0 ? null : _ % 2 == 0,
                State = _ % 4 == 0 ? null : (ReadingState) (_ % 3),
                Seen = _ % 5 == 0 ? null : new DateTimeOffset(2026, 1, 1 + _ % 4, 9, 30, 0, TimeSpan.Zero)
            })
        ];
    }
}

public sealed class ReadingContext(DbContextOptions<ReadingContext> options) :
    DbContext(options)
{
    public static string Schema { get; } = $"paging_{Guid.NewGuid():N}";

    public DbSet<Reading> Readings { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema(Schema);
        builder.Entity<Reading>().Property(_ => _.Id).ValueGeneratedNever();
    }
}
