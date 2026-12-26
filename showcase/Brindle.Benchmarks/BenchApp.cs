using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Brindle.Model;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// The API on a test server in this process, as <c>Brindle.Api</c> starts it, over a database that
/// is made and seeded the first time and found again every time after.
/// </summary>
/// <remarks>
/// A test server has no socket, so nothing here is a network's time: a figure is the client writing
/// a request, the server answering it, SQL Server doing what it was asked, and the client reading
/// the answer. The record of what is sent is off, since kept in memory it would grow with every
/// answer of a run; what recording adds to an answer is measured by Scry's own benchmarks.
/// </remarks>
sealed class BenchApp :
    IAsyncDisposable
{
    readonly WebApplication app;

    BenchApp(WebApplication app) =>
        this.app = app;

    /// <summary>The size every benchmark runs at, which the check replaces with the smallest.</summary>
    public static SeedSize Size { get; set; } = SeedSize.Benchmarks;

    // begin-snippet: brindleBenchApp
    public static async Task<BenchApp> Start()
    {
        // A database per size, on the machine's own LocalDB instance, kept between runs: seeding
        // the large one is minutes of work and is done once.
        var connection = $@"Server=(LocalDB)\MSSQLLocalDB;Database=BrindleBenchmarks{Size};Integrated Security=true;TrustServerCertificate=true";
        await Prepare(connection);

        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                EnvironmentName = "Development"
            });
        builder.WebHost.UseTestServer();

        // Nothing is written while something is timed.
        builder.Logging.ClearProviders();
        builder.Configuration[$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = connection;
        builder.Configuration[Brindle.Server.BrindleRecord.StoreSetting] = nameof(Brindle.Server.RecordStore.Off);

        // The seed's moment, so that what is overdue is what the seed made overdue.
        builder.Configuration["Brindle:Clock"] = Seed.ReferenceTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        ApiHost.Configure(builder);

        var app = builder.Build();
        ApiHost.Map(app);
        await app.StartAsync();
        return new(app);
    }
    // end-snippet

    static async Task Prepare(string connection)
    {
        var options = new DbContextOptionsBuilder<ClaimsContext>();

        // As UseBrindle opens it, with time enough for the large seed's statistics.
        options.UseSqlServer(
            connection,
            _ => _.MigrationsAssembly(typeof(BrindleDatabase).Assembly.GetName().Name).CommandTimeout(600));
        await using var context = new ClaimsContext(options.Options);
        await Migrate.Run(context);
        if (await Seed.Run(context, Seed.ReferenceTime, Size))
        {
            // Every table was filled after its statistics were made. Left as they were, the
            // planner would be choosing plans for empty tables.
            await context.Database.ExecuteSqlRawAsync("exec sp_createstats @fullscan = 'fullscan'");
            await context.Database.ExecuteSqlRawAsync("exec sp_updatestats");
        }

        Brindle.Server.SigningKeys.EnsureFirst(connection);
    }

    /// <summary>Signs in, and hands back the generated entry point and Scry's client under it.</summary>
    public async Task<BenchDesk> As(string login, AnswerCache? cache = null)
    {
        HttpMessageHandler top = new CookieJar(app.GetTestServer().CreateHandler());
        if (cache is not null)
        {
            top = new AnswerCacheHandler(cache)
            {
                InnerHandler = top
            };
        }

        var http = new HttpClient(top)
        {
            BaseAddress = new("http://localhost/")
        };
        await new SessionClient(http).SignIn(login);
        var scry = ScryClient.ForHttp(http, ApiHost.QueryRoute);
        return new(scry, new(scry));
    }

    /// <summary>The database itself, past every policy, for a benchmark to find a row to ask about.</summary>
    public ClaimsContext NewContext()
    {
        var options = new DbContextOptionsBuilder<ClaimsContext>();
        options.UseBrindle(app.Configuration[$"ConnectionStrings:{BrindleDatabase.ConnectionName}"]!);
        return new(options.Options);
    }

    /// <summary>
    /// A claim being assessed, for a benchmark to ask about: the one with the most written on it,
    /// or the first.
    /// </summary>
    public async Task<int> AssessingClaim(bool fullest)
    {
        await using var context = NewContext();
        var assessing = context.Claims.Where(_ => _.Status == Brindle.Model.ClaimStatus.Assessing);
        var ordered = fullest
            ? assessing.OrderByDescending(_ => _.Notes.Count).ThenBy(_ => _.Id)
            : assessing.OrderBy(_ => _.Id);
        return await EntityFrameworkQueryableExtensions.FirstAsync(ordered.Select(_ => _.Id));
    }

    /// <summary>Takes away the notes a benchmark wrote on a claim, so that the next run starts where this one did.</summary>
    public async Task<int> RemoveNotes(int claim, string text)
    {
        await using var context = NewContext();
        return await context.Database.ExecuteSqlAsync($"delete from ClaimNotes where ClaimId = {claim} and Text = {text}");
    }

    /// <summary>How many claims the database holds, archived ones included.</summary>
    public async Task<int> Claims()
    {
        await using var context = NewContext();
        return await EntityFrameworkQueryableExtensions.CountAsync(EntityFrameworkQueryableExtensions.IgnoreQueryFilters(context.Claims));
    }

    public ValueTask DisposeAsync() =>
        app.DisposeAsync();
}

sealed record BenchDesk(ScryClient Scry, ScryQuery Query);

/// <summary>
/// How every benchmark here is run: in this process, since each needs a server and a database it
/// would otherwise start again in a process of its own, and with what it allocated beside its time.
/// </summary>
sealed class BrindleConfig :
    ManualConfig
{
    public BrindleConfig()
    {
        AddJob(
            Job.Default
                .WithToolchain(InProcessEmitToolchain.Default)
                .WithWarmupCount(5)
                .WithIterationCount(15));
        AddDiagnoser(MemoryDiagnoser.Default);
    }
}
