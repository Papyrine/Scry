using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

/// <summary>
/// A model for walking pages over: a row with a key of every type a cursor can hold, each of which may
/// be null, as an entity, behind a policy, in a collection, and in memory. Compiled rather than
/// declared, since the shared model is the whole of this assembly and its description is a snapshot in
/// a dozen places.
/// </summary>
/// <remarks>
/// The rows are made from their position, so that each key has ties, has nulls among its values, and is
/// in no other key's order. Two are null in every row.
/// </remarks>
sealed class PagingModel(ScryProcessor processor, Type contextType, string connection, IAsyncDisposable? database) :
    IAsyncDisposable
{
    public const int RowCount = 24;

    /// <summary>Every key that may be null, by name.</summary>
    public static IReadOnlyList<string> NullableKeys { get; } =
    [
        "Rank", "Tally", "Amount", "Ratio", "Flag", "Token", "Level", "At", "Stamped", "Day", "Hour", "Span", "Label", "Secret", "Nothing", "Never"
    ];

    const string source =
        """
        public enum Level
        {
            Low,
            Middle,
            High
        }

        public abstract class Row
        {
            public int Id { get; set; }
            public int Shelf { get; set; }
            public string Title { get; set; } = "";
            public int? Rank { get; set; }
            public long? Tally { get; set; }
            public decimal? Amount { get; set; }
            public double? Ratio { get; set; }
            public bool? Flag { get; set; }
            public Guid? Token { get; set; }
            public Level? Level { get; set; }
            public DateTime? At { get; set; }
            public DateTimeOffset? Stamped { get; set; }
            public DateOnly? Day { get; set; }
            public TimeOnly? Hour { get; set; }
            public TimeSpan? Span { get; set; }
            public string? Label { get; set; }

            [Sensitive]
            public string? Secret { get; set; }

            public string? Nothing { get; set; }
            public int? Never { get; set; }

            static string[] titles = ["Pear", "pear", "fig", "PEAR", "Fig", "apple", "pear "];
            static string?[] labels = ["banana", null, "Banana", "apple", "", "BANANA", null, "cherry", "Apple"];

            public static List<T> Make<T>()
                where T : Row, new() =>
                [.. Enumerable.Range(1, 24).Select(_ => new T
                {
                    Id = _ * 7 % 25,
                    Shelf = _ % 3,
                    Title = titles[_ % titles.Length],
                    Rank = _ % 5 == 0 ? null : _ % 4 - 1,
                    Tally = _ % 4 == 0 ? null : 5_000_000_000 * (_ % 3),
                    Amount = _ % 6 == 0 ? null : _ % 5 + 0.25m,
                    Ratio = _ % 7 == 0 ? null : 1.0 / (_ % 4 + 1),
                    Flag = _ % 3 == 0 ? null : _ % 2 == 0,
                    Token = _ % 4 == 0 ? null : new Guid(_ % 9 * 97, (short) (_ % 9), 0, 0, 0, 0, 0, 0, 0, 0, (byte) (200 - _ % 9 * 11)),
                    Level = _ % 4 == 0 ? null : (Level) (_ % 3),
                    At = _ % 6 == 0 ? null : new DateTime(2026, 1, 20 - _ % 5, 9, 30, 0),
                    Stamped = _ % 5 == 0 ? null : new DateTimeOffset(2026, 1, 1 + _ % 4, 9, 30, 0, TimeSpan.FromHours(_ % 2)),
                    Day = _ % 7 == 0 ? null : new DateOnly(2026, 3, 28 - _ % 6),
                    Hour = _ % 5 == 0 ? null : new TimeOnly(_ % 4 + 1, 15),
                    Span = _ % 6 == 0 ? null : TimeSpan.FromMinutes(_ % 5 * 13),
                    Label = labels[_ % labels.Length],
                    Secret = _ % 4 == 0 ? null : "s" + _ % 3
                })];
        }

        [Queryable]
        public class Entry : Row
        {
            public int? CrateId { get; set; }
        }

        [Queryable]
        public class Crate
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";

            [QueryableCollection]
            public List<Entry> Entries { get; set; } = [];
        }

        // Every row but those on the second shelf, which nobody is shown.
        [Queryable]
        [ReturnableWith<GuardedPolicy>]
        public class Guarded : Row;

        public class GuardedPolicy : IReturnablePolicy<Guarded>
        {
            public IQueryable<Guarded> Filter(IQueryable<Guarded> source, ScryPolicyContext context) =>
                source.Where(_ => _.Shelf != 1);
        }

        // Told apart by two columns together and by neither alone.
        [Queryable]
        public class Cell
        {
            public int Line { get; set; }
            public string Column { get; set; } = "";
            public string? Note { get; set; }

            public static List<Cell> Make() =>
                [.. Enumerable.Range(0, 24).Select(_ => new Cell
                {
                    Line = _ % 4,
                    Column = "c" + _ / 4,
                    Note = _ % 5 == 0 ? null : "n" + _ % 3
                })];
        }

        [QueryablePoco]
        public class Loose : Row;

        public sealed class PagingContext(DbContextOptions options) :
            DbContext(options)
        {
            protected override void OnModelCreating(ModelBuilder builder)
            {
                builder.Entity<Crate>().ToTable("PagingCrates").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Cell>().ToTable("PagingCells").HasKey(_ => new { _.Line, _.Column });
                builder.Entity<Entry>().ToTable("PagingEntries").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Entry>().Property(_ => _.Amount).HasPrecision(9, 2);
                builder.Entity<Guarded>().ToTable("PagingGuarded").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Guarded>().Property(_ => _.Amount).HasPrecision(9, 2);
            }

            public void Seed()
            {
                var entries = Row.Make<Entry>();
                Set<Crate>().AddRange(
                    new Crate { Id = 1, Name = "First", Entries = [.. entries.Where(_ => _.Id % 2 == 0)] },
                    new Crate { Id = 2, Name = "Second", Entries = [.. entries.Where(_ => _.Id % 2 == 1)] });
                Set<Guarded>().AddRange(Row.Make<Guarded>());
                Set<Cell>().AddRange(Cell.Make());
                SaveChanges();
            }
        }
        """;

    static Lazy<Assembly> model = new(() => CompiledModel.Compile(source).Assembly);

    public ScryProcessor Processor => processor;

    /// <summary>The model in tables of its own, in a database of its own.</summary>
    public static async Task<PagingModel> Start(string name, Action<ScryOptions>? configure = null)
    {
        var database = await TestContext.CreateIsolated(name);
        var created = new PagingModel(Create(configure), ContextType, database.ConnectionString, database);
        await using var context = created.Open();
        var tables = (RelationalDatabaseCreator) context.GetService<IDatabaseCreator>();
        await tables.CreateTablesAsync();
        ContextType.GetMethod("Seed")!.Invoke(context, null);
        return created;
    }

    /// <summary>The model with no database behind it, for the in-memory source and for SQL that is only read.</summary>
    public static PagingModel Unopened(Action<ScryOptions>? configure = null) =>
        new(Create(configure), ContextType, @"Server=(localdb)\ScryUnused;Database=ScryUnused", database: null);

    public static Type ContextType => model.Value.GetType("PagingContext")!;

    /// <summary>A type of the model, by its name.</summary>
    public static Type Row(string name) =>
        model.Value.GetType(name)!;

    /// <summary>The in-memory source's rows.</summary>
    public static IList Loose()
    {
        var type = Row("Loose");
        return (IList) Row("Row").GetMethod("Make")!.MakeGenericMethod(type).Invoke(null, null)!;
    }

    /// <summary>What rebinds a query onto the model's types.</summary>
    public static ExpressionBuilder Builder() =>
        builder.Value;

    static Lazy<ExpressionBuilder> builder = new(() =>
    {
        var options = new ScryOptions(ContextType)
        {
            PocoSources =
            {
                [Row("Loose")] = _ => Loose().AsQueryable()
            }
        };
        return new(Schema.Build(options), options);
    });

    static ScryProcessor Create(Action<ScryOptions>? configure)
    {
        var rows = Loose();
        var options = new ScryOptions(ContextType)
        {
            MaxPageSize = 100,
            PocoSources =
            {
                [Row("Loose")] = _ => rows.AsQueryable()
            }
        };
        configure?.Invoke(options);
        return new(Schema.Build(options), options);
    }

    public DbContext Open() =>
        Open(_ => _.UseSqlServer(connection));

    /// <summary>A context over whatever <paramref name="configure"/> names in place of the model's own database.</summary>
    public DbContext Open(Action<DbContextOptionsBuilder> configure)
    {
        var options = new DbContextOptionsBuilder();
        configure(options);
        return (DbContext) Activator.CreateInstance(contextType, options.Options)!;
    }

    /// <summary>
    /// An ordering, read from its keys as they are written in a query string: <c>Rank,-Label</c> is by
    /// rank ascending, then by label descending.
    /// </summary>
    public static IReadOnlyList<QueryOp> Ordering(string keys)
    {
        var operators = new List<QueryOp>();
        foreach (var key in keys.Split(','))
        {
            var member = new MemberNode([key.TrimStart('-')]);
            var descending = key.StartsWith('-');
            operators.Add(operators.Count == 0 ? new OrderByOp(member, descending) : new ThenByOp(member, descending));
        }

        return operators;
    }

    /// <summary>
    /// Every row in order, asked for with no paging at all: what the database itself says the order is,
    /// the tie broken as the server breaks one.
    /// </summary>
    public List<string> All(DbContext context, string root, string keys, params IReadOnlyList<QueryOp> shape)
    {
        var tiebreak = Keys(root).Where(_ => !keys.Split(',').Any(key => key.TrimStart('-') == _));
        var ordering = Ordering(string.Join(',', [keys, .. tiebreak]));
        var payload = processor.Execute(QueryRequest.Create(root, [.. shape, .. ordering, Identity(root)]), context).Payload;
        return Items(payload);
    }

    public Paged Page(DbContext context, string root, string keys, int size, string? cursor, params IReadOnlyList<QueryOp> shape)
    {
        var request = QueryRequest.Create(root, [.. shape, .. Ordering(keys), Identity(root), new PageOp(size, cursor)]);
        var payload = processor.Execute(request, context).Payload;
        return new(Items(payload.GetProperty("items")), payload.GetProperty("hasMore").GetBoolean(), Text(payload, "cursor"), Text(payload, "previous"));
    }

    static string? Text(JsonElement payload, string name)
    {
        if (payload.TryGetProperty(name, out var value))
        {
            return value.GetString();
        }

        return null;
    }

    static List<string> Items(JsonElement items) =>
        [.. items.EnumerateArray().Select(_ => _.GetRawText())];

    // What tells one row from another, which is all a walk compares.
    static SelectOp Identity(string root) =>
        new(new([.. Keys(root).Select(_ => new ProjectionMember(_, new NodeValue(new MemberNode([_]))))]));

    static string[] Keys(string root)
    {
        if (root == "Cell")
        {
            return ["Line", "Column"];
        }

        return ["Id"];
    }

    public async ValueTask DisposeAsync()
    {
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    public sealed record Paged(List<string> Items, bool HasMore, string? Cursor, string? Previous);
}
