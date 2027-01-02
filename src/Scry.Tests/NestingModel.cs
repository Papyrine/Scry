using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

/// <summary>
/// A model for objects built inside objects, and inside the elements of a list: a depot's crates, each
/// of which reaches a row that may not be there, one a row policy may hide, one a mask may hide, and a
/// value it holds itself. Compiled rather than declared, for the reason <see cref="PagingModel"/> is.
/// </summary>
sealed class NestingModel(ScryProcessor processor, SqlDatabase<TestContext> database) :
    IAsyncDisposable
{
    const string source =
        """
        [Queryable]
        public class Depot
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";

            [QueryableCollection]
            public List<Crate> Crates { get; set; } = [];

            // Binary values in a column of their own, declared each way a list of them can be.
            [QueryableCollection]
            public List<byte[]> Scans { get; set; } = [];

            [QueryableCollection]
            public byte[][] Stamps { get; set; } = [];

            [QueryableCollection]
            public IReadOnlyList<byte[]> Prints { get; set; } = [];
        }

        [Queryable]
        public class Crate
        {
            public int Id { get; set; }
            public string Code { get; set; } = "";
            public string Bay { get; set; } = "";
            public byte[] Label { get; set; } = [];

            public int DepotId { get; set; }
            public Depot? Depot { get; set; }

            public Size Size { get; set; } = new();

            // There or not, and read with nothing between.
            public int? CarrierId { get; set; }
            public Carrier? Carrier { get; set; }

            // Read through a row policy.
            public int? BrokerId { get; set; }
            public Broker? Broker { get; set; }

            // Shown in the first bay and nowhere else.
            public int? InspectorId { get; set; }

            [Masked<FirstBay>]
            public Inspector? Inspector { get; set; }
        }

        [QueryableComplex]
        public class Size
        {
            public int Height { get; set; }
            public int Width { get; set; }
        }

        [Queryable]
        public class Carrier
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public int Licence { get; set; }
            public byte[] Seal { get; set; } = [];
            public int? CountryId { get; set; }
            public Country? Country { get; set; }

            [Sensitive]
            public string Contact { get; set; } = "";

            [QueryIgnore]
            public string Terms { get; set; } = "";
        }

        [Queryable]
        [ReturnableWith<ApprovedOnly>]
        public class Broker
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public bool Approved { get; set; }
            public int Grade { get; set; }
            public int? CountryId { get; set; }
            public Country? Country { get; set; }
        }

        [Queryable]
        public class Inspector
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public int Badge { get; set; }
            public int? CountryId { get; set; }
            public Country? Country { get; set; }
        }

        [Queryable]
        public class Country
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
        }

        public class ApprovedOnly : IReturnablePolicy<Broker>
        {
            public IQueryable<Broker> Filter(IQueryable<Broker> source, ScryPolicyContext context) =>
                source.Where(_ => _.Approved);
        }

        public class FirstBay : IMaskPolicy<Crate>
        {
            public System.Linq.Expressions.Expression<Func<Crate, bool>> Visible(ScryPolicyContext context) =>
                _ => _.Bay == "A";
        }

        public sealed class NestingContext(DbContextOptions options) :
            DbContext(options)
        {
            protected override void OnModelCreating(ModelBuilder builder)
            {
                builder.Entity<Depot>().ToTable("NestingDepots").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Crate>().ToTable("NestingCrates").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Crate>().ComplexProperty(_ => _.Size);
                builder.Entity<Carrier>().ToTable("NestingCarriers").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Broker>().ToTable("NestingBrokers").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Inspector>().ToTable("NestingInspectors").Property(_ => _.Id).ValueGeneratedNever();
                builder.Entity<Country>().ToTable("NestingCountries").Property(_ => _.Id).ValueGeneratedNever();
            }

            public void Seed()
            {
                var norway = new Country { Id = 1, Name = "Norway" };
                var swift = new Carrier { Id = 1, Name = "Swift", Licence = 11, Seal = [9, 8, 7], Contact = "555", Country = norway };
                var atlas = new Carrier { Id = 2, Name = "Atlas", Licence = 22 };
                var hale = new Broker { Id = 1, Name = "Hale", Approved = true, Grade = 7, Country = norway };
                var voss = new Broker { Id = 2, Name = "Voss", Approved = false, Grade = 9, Country = norway };
                var ines = new Inspector { Id = 1, Name = "Ines", Badge = 501, Country = norway };

                // The first crate has everything, the second nothing it is shown, the third only a
                // carrier with no country.
                Set<Depot>().AddRange(
                    new Depot
                    {
                        Id = 1,
                        Name = "North",
                        Scans = [[11, 12], [13]],
                        Stamps = [[21, 22], [23]],
                        Prints = [[31, 32], [33]],
                        Crates =
                        [
                            new Crate { Id = 1, Code = "C1", Bay = "A", Label = [1, 2, 3], Size = new() { Height = 10, Width = 20 }, Carrier = swift, Broker = hale, Inspector = ines },
                            new Crate { Id = 2, Code = "C2", Bay = "B", Label = [4, 5], Size = new() { Height = 30, Width = 40 }, Broker = voss, Inspector = ines }
                        ]
                    },
                    new Depot
                    {
                        Id = 2,
                        Name = "South",
                        Crates = [new Crate { Id = 3, Code = "C3", Bay = "A", Size = new() { Height = 50, Width = 60 }, Carrier = atlas }]
                    },
                    new Depot { Id = 3, Name = "West" });
                SaveChanges();
            }
        }
        """;

    static Lazy<Assembly> model = new(() => CompiledModel.Compile(source).Assembly);

    static Type ContextType => model.Value.GetType("NestingContext")!;

    public ScryProcessor Processor => processor;

    /// <summary>The model in tables of its own, in a database of its own.</summary>
    public static async Task<NestingModel> Start(string name)
    {
        var database = await TestContext.CreateIsolated(name);
        var created = new NestingModel(Create(), database);
        await using var context = created.Open();
        var tables = (RelationalDatabaseCreator) context.GetService<IDatabaseCreator>();
        await tables.CreateTablesAsync();
        ContextType.GetMethod("Seed")!.Invoke(context, null);
        return created;
    }

    /// <summary>A processor over the model, with whatever <paramref name="configure"/> sets.</summary>
    public static ScryProcessor Create(Action<ScryOptions>? configure = null)
    {
        var options = new ScryOptions(ContextType);
        configure?.Invoke(options);
        return new(Schema.Build(options), options);
    }

    public DbContext Open() =>
        (DbContext) Activator.CreateInstance(ContextType, new DbContextOptionsBuilder().UseSqlServer(database.ConnectionString).Options)!;

    /// <summary>A client whose requests are answered by <paramref name="answering"/>, or by the model's own processor.</summary>
    public ScryClient Client(DbContext context, ScryProcessor? answering = null) =>
        new((request, _) => Task.FromResult((answering ?? processor).Execute(request, context)));

    public ValueTask DisposeAsync() =>
        database.DisposeAsync();

    // What a generated client holds for the model. Everything read through a navigation is nullable
    // here, so that a projection of one says what an absent row reads as.
    public class DepotModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
        public IReadOnlyList<CrateModel> Crates { get; init; } = null!;
        public IReadOnlyList<byte[]> Scans { get; init; } = null!;
        public IReadOnlyList<byte[]> Stamps { get; init; } = null!;
        public IReadOnlyList<byte[]> Prints { get; init; } = null!;
    }

    public class CrateModel
    {
        public int Id { get; init; }
        public string Code { get; init; } = null!;
        public string Bay { get; init; } = null!;
        public byte[] Label { get; init; } = null!;
        public DepotModel? Depot { get; init; }
        public SizeModel Size { get; init; } = null!;
        public CarrierModel? Carrier { get; init; }
        public BrokerModel? Broker { get; init; }
        public InspectorModel? Inspector { get; init; }
    }

    public class SizeModel
    {
        public int Height { get; init; }
        public int Width { get; init; }
    }

    public class CarrierModel
    {
        public int Id { get; init; }
        public string? Name { get; init; }
        public int Licence { get; init; }
        public byte[] Seal { get; init; } = null!;
        public string Contact { get; init; } = null!;
        public CountryModel? Country { get; init; }
    }

    public class BrokerModel
    {
        public int Id { get; init; }
        public string? Name { get; init; }
        public int Grade { get; init; }
        public CountryModel? Country { get; init; }
    }

    public class InspectorModel
    {
        public int Id { get; init; }
        public string? Name { get; init; }
        public int Badge { get; init; }
        public CountryModel? Country { get; init; }
    }

    public class CountryModel
    {
        public int Id { get; init; }
        public string? Name { get; init; }
    }
}
