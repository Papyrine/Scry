using Brindle.Model;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// The API, hosted in this process on a test server: the same <see cref="ApiHost"/> that
/// <c>Brindle.Api</c>'s <c>Program.cs</c> runs, over a database of its own. Nothing about the
/// application is restated here, so a test that passes is a statement about the real startup.
/// </summary>
public sealed class BrindleApp :
    IAsyncDisposable
{
    readonly WebApplication app;
    readonly SqlDatabase<ClaimsContext> database;

    BrindleApp(WebApplication app, SqlDatabase<ClaimsContext> database, CapturedLog log)
    {
        this.app = app;
        this.database = database;
        Log = log;
    }

    /// <summary>What the server has logged at warning or above.</summary>
    public CapturedLog Log { get; }

    /// <param name="name">
    /// Names the database. Two servers alive at once need two names: building a name a live server
    /// holds takes its database away from under it.
    /// </param>
    // begin-snippet: brindleTestServer
    public static async Task<BrindleApp> Start(string name, Action<ConfigurationManager>? configure = null)
    {
        var database = await TestDatabase.Build(name);

        // From before the server's first command, for the tests that count them.
        global::Statements.Listen();

        // Development, so that the container checks every registration and every scope as it starts.
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                EnvironmentName = "Development"
            });
        builder.WebHost.UseTestServer();
        var log = new CapturedLog();
        builder.Logging.AddProvider(log);
        builder.Configuration[$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = database.ConnectionString;

        // The moment the seed was made at, so that what a command writes is dated the same every run.
        // The desk's clock and not the host's: a sign-in is timed by the host's, and a ticket dated
        // at the seed's moment has long expired by the time a live query asks how long it may be held.
        builder.Configuration["Brindle:Clock"] = Seed.ReferenceTime.ToString("O", CultureInfo.InvariantCulture);

        // What is sent is recorded, as it is anywhere Brindle is deployed, in the process.
        builder.Configuration[Brindle.Server.BrindleRecord.StoreSetting] = nameof(Brindle.Server.RecordStore.Memory);

        // One agent, with a key of its own, reading as the fraud analyst reads.
        builder.Configuration["Brindle:Agents:0:Name"] = "claims-assistant";
        builder.Configuration["Brindle:Agents:0:Key"] = AgentKey;
        builder.Configuration["Brindle:Agents:0:As"] = "dana";

        // The stand-ins for the bank and the screening run, quick enough for a test to wait out and
        // slow enough for a command to be seen pending first.
        builder.Configuration["Brindle:Work:BankDelay"] = "00:00:00.600";
        builder.Configuration["Brindle:Work:ScreeningDelay"] = "00:00:00.050";
        builder.Configuration["Brindle:CommandSyncWindow"] = "00:00:00.150";
        configure?.Invoke(builder.Configuration);
        ApiHost.Configure(builder);

        var app = builder.Build();
        ApiHost.Map(app);
        await app.StartAsync();
        return new(app, database, log);
    }
    // end-snippet

    public IServiceProvider Services => app.Services;

    /// <summary>Every command this server's database has been sent, by anyone, in order.</summary>
    public IReadOnlyList<string> Statements() =>
        global::Statements.To(new SqlConnectionStringBuilder(database.ConnectionString).InitialCatalog);

    /// <summary>What carries a request to this server, for a client that brings everything else itself.</summary>
    public HttpMessageHandler Handler() =>
        app.GetTestServer().CreateHandler();

    /// <summary>A client that has not signed in.</summary>
    public HttpClient Anonymous() =>
        new(new CookieJar(app.GetTestServer().CreateHandler()))
        {
            BaseAddress = new("http://localhost/")
        };

    /// <summary>Signs in as that login, and hands back everything a front end would then hold.</summary>
    /// <param name="cache">
    /// Answers to keep, for a caller who behaves as a browser does: sends the tag of an answer it
    /// holds, and is told where nothing changed. Without one every query is answered in full.
    /// </param>
    /// <param name="above">A handler to put over everything else, as the app puts the Lens's, or several, each over the next.</param>
    public async Task<Desk> As(string login, AnswerCache? cache = null, DelegatingHandler? above = null)
    {
        // The recorder is below the cache, so it lists what went to the server and what came back.
        var traffic = new Traffic(new CookieJar(app.GetTestServer().CreateHandler()));
        HttpMessageHandler top = traffic;
        if (cache is not null)
        {
            top = new AnswerCacheHandler(cache)
            {
                InnerHandler = traffic
            };
        }

        if (above is not null)
        {
            var lowest = above;
            while (lowest.InnerHandler is DelegatingHandler next)
            {
                lowest = next;
            }

            lowest.InnerHandler = top;
            top = above;
        }

        var http = new HttpClient(top)
        {
            BaseAddress = new("http://localhost/")
        };
        var session = await new SessionClient(http).SignIn(login);
        var scry = ScryClient.ForHttp(http, ApiHost.QueryRoute);

        // Signing in is not what any test counts.
        traffic.Clear();
        return new(http, scry, new(scry), session, traffic);
    }

    /// <summary>The key the test server's agent presents. It asks as the fraud analyst.</summary>
    public const string AgentKey = "a-key-issued-to-the-claims-assistant";

    /// <summary>A client that presents a key, as an agent does, and holds no cookie.</summary>
    public HttpClient Agent(string key = AgentKey)
    {
        var http = new HttpClient(app.GetTestServer().CreateHandler())
        {
            BaseAddress = new("http://localhost/")
        };
        http.DefaultRequestHeaders.Authorization = new("Bearer", key);
        return http;
    }

    /// <summary>The database itself, past every policy: for a test to arrange a row or to check one.</summary>
    public ClaimsContext NewContext()
    {
        var options = new DbContextOptionsBuilder<ClaimsContext>();
        options.UseBrindle(database.ConnectionString);
        return new(options.Options);
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        await database.DisposeAsync();
    }
}

/// <summary>
/// One signed-in caller: their HTTP client, Scry's client over it, the generated entry point, and
/// everything they have sent since signing in.
/// </summary>
public sealed record Desk(HttpClient Http, ScryClient Scry, ScryQuery Query, Session Session, Traffic Traffic);

/// <summary>
/// One server for every test that only reads. Starting a server clones a database, which is the
/// slow part, and reads cannot disturb one another.
/// </summary>
public static class SharedApp
{
    static readonly Lazy<Task<BrindleApp>> instance = new(() => BrindleApp.Start("Shared"));

    public static Task<BrindleApp> Instance => instance.Value;
}
