using Microsoft.EntityFrameworkCore;
using Sample.CommandHandlers;
using Sample.Model;

/// <summary>
/// An in-process Scry server wired up exactly like <c>Sample.WebServer</c>'s <c>Program.cs</c>, but
/// hosted on <see cref="TestServer"/> so tests can drive the real query pipeline without a socket.
/// Each instance runs against its own LocalDB database, cloned from a seeded template.
/// </summary>
public sealed class ScryTestServer :
    IAsyncDisposable
{
    // An instance apart from Sample.WebServer's, which the browser suite runs beside these. The two
    // declare their templates in different assemblies, so their timestamps never agree: on one
    // instance each would rebuild the template under the other.
    static SqlInstance<SampleContext> sqlInstance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: _ =>
        {
            SampleContext.Initialize(_);
            return Task.CompletedTask;
        },
        storage: Storage.FromSuffix<SampleContext>("Tests"));

    WebApplication app;
    SqlDatabase<SampleContext> database;

    ScryTestServer(WebApplication app, SqlDatabase<SampleContext> database)
    {
        this.app = app;
        this.database = database;
    }

    /// <param name="conditionalRequests">
    /// Answers repeats conditionally, as <c>Program.cs</c> does. Off by default: it puts an
    /// <c>ETag</c> on every URL-borne response, and the value moves with the database's log position,
    /// which would be churn in the snapshots of the other fixtures that share one of these servers.
    /// </param>
    /// <param name="environment">
    /// The hosting environment name, where a test needs one other than the default. The explorer's
    /// default guard reads it: outside Development the explorer is unmapped, which is what the
    /// guard tests exercise.
    /// </param>
    /// <param name="explorer">
    /// Maps the explorer with these options, where given. Null maps none, which is what every fixture
    /// but the guard tests wants — the browser suite drives the real server for the explorer itself.
    /// </param>
    /// <param name="databaseSuffix">
    /// Separates the databases of two servers a single member starts, which the caller info alone
    /// cannot tell apart.
    /// </param>
    /// <param name="liveQueries">
    /// Serves live queries, as <c>Program.cs</c> does, with the change interceptor on the server's own
    /// contexts. Off by default, so the fixtures that share a server are wired as they always were.
    /// Throttled lightly and never polled, so a test waits for the change it made and nothing else.
    /// </param>
    /// <param name="deltaChanges">
    /// Watches the database's change marker for live queries, as <c>Program.cs</c> does. Apart from
    /// <paramref name="liveQueries"/> so that a test can show it working alone: a write through
    /// <see cref="NewContext"/> passes no interceptor, and only this sees it.
    /// </param>
    /// <param name="commands">
    /// Serves the model's commands with the sample's handlers, as <c>Program.cs</c> does. Off by
    /// default, as it is on every server that does not say otherwise. With <paramref name="liveQueries"/>
    /// a handler's save reaches the live queries through the interceptor, and only through it: the poll
    /// is off, so a change signal that went missing fails a test rather than hiding behind the poll.
    /// </param>
    /// <param name="slowDelay">How long a rename to a name containing "slow" takes, where not the sample's five seconds.</param>
    /// <param name="allowCreate">Whether the create policy lets anyone hire.</param>
    /// <param name="configure">What a test sets beside all of that.</param>
    public static async Task<ScryTestServer> StartAsync(
        bool conditionalRequests = false,
        string? environment = null,
        Action<ScryExplorerOptions>? explorer = null,
        string? databaseSuffix = null,
        bool liveQueries = false,
        bool deltaChanges = false,
        bool commands = false,
        TimeSpan? slowDelay = null,
        bool allowCreate = true,
        Action<ScryOptions>? configure = null,
        [CallerFilePath] string testFile = "",
        [CallerMemberName] string memberName = "")
    {
        // A database per caller, not one per call of this method: EfLocalDb names the database after
        // the member asking for it, so passing the caller's own info through is what keeps the fixtures
        // apart. Building a name some live server already holds detaches and re-clones the database
        // underneath it, and every query that server answers afterwards fails.
        var database = await sqlInstance.Build(
            testFile: testFile,
            databaseSuffix: databaseSuffix,
            memberName: memberName);

        if (conditionalRequests || deltaChanges)
        {
            await QuietTheLog(database);
        }

        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                EnvironmentName = environment
            });
        builder.WebHost.UseTestServer();
        var services = builder.Services;
        services.AddDbContext<SampleContext>((services, options) =>
        {
            options.UseSqlServer(database.ConnectionString);
            if (liveQueries)
            {
                options.AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>());
            }
        });
        services.AddSingleton<RegionGrants>();
        services.AddSingleton<RegionAccessPolicy>();
        if (commands)
        {
            services.AddSampleCommandHandlers();
            services.Configure<SampleCommandOptions>(
                _ =>
                {
                    _.SlowDelay = slowDelay ?? _.SlowDelay;
                    _.AllowCreate = allowCreate;
                });
        }

        services.AddScry<SampleContext>(options =>
        {
            options.AddPocoSource(Holiday.Seed());
            options.AddAttachmentPolicy<Department, HandbookPolicy>();
            options.AddAttachmentPolicy<Employee, PhotoPolicy>();
            options.MaxPageSize = 200;
            options.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);
            if (conditionalRequests)
            {
                options.UseDeltaFreshness<SampleContext>();
                options.CacheScope = _ => $"sample-{_.RequestServices.GetRequiredService<RegionGrants>().Version}";
            }

            if (liveQueries || deltaChanges)
            {
                options.MaxSubscriptions = 100;
                options.SubscriptionThrottle = TimeSpan.FromMilliseconds(50);
                options.SubscriptionPollInterval = null;
            }

            if (deltaChanges)
            {
                options.UseDeltaChanges<SampleContext>();
                options.ChangeProbeInterval = TimeSpan.FromMilliseconds(100);
            }

            if (commands)
            {
                options.UseSampleCommands();
            }

            configure?.Invoke(options);
        });

        if (liveQueries)
        {
            services.AddSignalR();
        }

        var app = builder.Build();
        app.MapScry("/api/query");
        if (liveQueries)
        {
            app.MapScryHub("/api/query-hub");
        }

        if (explorer is not null)
        {
            app.MapScryExplorer(explorer);
        }

        // The sample's own endpoints behind the cached row policy, mirrored from Program.cs so the
        // page under test drives the same two things here as it does in the running app.
        app.MapGet("/api/grants", (RegionGrants grants) =>
            new GrantState([.. RegionGrants.Regions], [.. grants.For("sample")], grants.Lookups));

        app.MapPost(
            "/api/grants/{region}",
            (string region, bool allowed, RegionGrants grants, ScryPolicyCache cache) =>
            {
                grants.Set("sample", region, allowed);
                cache.InvalidateScope<Order>("sample");
                return Results.NoContent();
            });

        app.MapPost(
            "/api/orders/{id:int}/touch",
            async (int id, SampleContext data) =>
            {
                var order = await data.Orders.FindAsync(id);
                if (order is null)
                {
                    return Results.NotFound();
                }

                order.Revision = await EntityFrameworkQueryableExtensions.MaxAsync(data.Orders, _ => _.Revision) + 1;
                await data.SaveChangesAsync();
                return Results.NoContent();
            });

        // The write the /live pages drive besides the RepriceOrder command, mirrored from Program.cs:
        // one only the host can report.
        app.MapPost(
            "/api/orders/reprice-bulk",
            async (SampleContext data, ScryChanges changes) =>
            {
                await data.Orders.ExecuteUpdateAsync(_ => _.SetProperty(_ => _.Amount, _ => _.Amount + 1));
                changes.Notify<Order>();
                return Results.NoContent();
            });

        await app.StartAsync();

        return new(app, database);
    }

    /// <summary>
    /// Makes the log position Delta reads move when a write commits, and for nothing else, as
    /// <c>Program.cs</c> does for the sample. Two things about a database EfLocalDb clones say
    /// otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// EfLocalDb forces delayed durability on its template, for speed: a commit returns before its log
    /// records are flushed, and the position Delta reads is that of the flushed log. So a write shows
    /// up some tens of milliseconds after it committed, at a moment of the server's choosing — which
    /// lands as readily in the middle of a later exchange as before it.
    /// </para>
    /// <para>
    /// And Query Store, on by default, writes to a new database around half a second after it is
    /// opened, with no write from anyone.
    /// </para>
    /// <para>
    /// The flush is for what the two statements before it wrote themselves, under the setting they
    /// were turning off.
    /// </para>
    /// </remarks>
    static async Task QuietTheLog(SqlDatabase<SampleContext> database)
    {
        await using var command = database.Connection.CreateCommand();
        command.CommandText =
            """
            alter database current set delayed_durability = disabled;
            alter database current set query_store = off;
            exec sp_flush_log;
            """;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A context over this server's database, for a test that needs to write to it.</summary>
    public SampleContext NewContext() =>
        database.NewDbContext();

    /// <summary>An <see cref="HttpClient"/> bound to the test server, rooted at the query endpoint.</summary>
    public HttpClient CreateClient() =>
        app.GetTestClient();

    /// <summary>The raw handler, for composing into a custom <see cref="HttpClient"/> pipeline.</summary>
    public HttpMessageHandler CreateHandler() =>
        app.GetTestServer().CreateHandler();

    /// <summary>A <see cref="ScryClient"/> pointed at the live query endpoint.</summary>
    public ScryClient CreateScryClient() =>
        ScryClient.ForHttp(CreateClient(), "/api/query");

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        await database.DisposeAsync();
    }
}
