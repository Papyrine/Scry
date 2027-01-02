class Program
{
    // Back the sample with EfLocalDb: each launch runs against a fresh LocalDB database, cloned from a
    // seeded template. EfLocalDb manages its own instance and self-heals orphaned files, so the sample
    // can never wedge on a leftover .mdf the way a fixed-name EnsureCreated database can.
    static SqlInstance<SampleContext> sqlInstance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: _ =>
        {
            SampleContext.Initialize(_);
            return Task.CompletedTask;
        });

    static async Task Main(string[] args)
    {
        // Named after this method, unless the launcher names it. The browser suite runs several of these
        // servers at once, and EfLocalDb takes an existing database of the same name offline to replace
        // it — under whichever server was already running on it.
        var name = Environment.GetEnvironmentVariable("SAMPLE_DATABASE");
        SqlDatabase<SampleContext> database;
        if (name is null)
        {
            database = await sqlInstance.Build();
        }
        else
        {
            database = await sqlInstance.Build(name);
        }

        await QuietTheLog(database);

        var builder = WebApplication.CreateBuilder(args);

        // Serve the Blazor client's static web assets even when not running in the Development environment.
        builder.WebHost.UseStaticWebAssets();

        // The interceptor reports what this context saves, so the live queries reading it are asked
        // again at once. Resolved rather than constructed: AddScry registers it, wired to the same
        // place the server listens.
        // begin-snippet: changeInterceptor
        var services = builder.Services;
        services
            .AddDbContext<SampleContext>((services, options) => options
                .UseSqlServer(database.ConnectionString)
                .AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>()));
        // end-snippet

        // The sample's own authorization data, and the policy that reads it. The policy is resolved
        // from here rather than constructed, which is what lets it take a dependency at all.
        services.AddSingleton<RegionGrants>();
        services.AddSingleton<RegionAccessPolicy>();

        // begin-snippet: sampleCommandHandlers
        // The handlers for the model's commands — every one of them, since a server with commands on
        // routes them all — and what they are tuned by, from the Sample:Commands section.
        services.AddSampleCommandHandlers(builder.Configuration);
        // end-snippet

        // The /mailbox page's payroll: a queue and a worker in this process, standing in for a bus and
        // another process. A singleton, since it is both the dispatcher the server hands commands to
        // and the hosted service that works through them.
        var payrollDelay = builder.Configuration.GetValue("Sample:Payroll:Delay", TimeSpan.FromSeconds(5));
        services.AddSingleton(_ => new Payroll(payrollDelay, _.GetRequiredService<IServiceScopeFactory>(), _.GetRequiredService<ILogger<Payroll>>()));
        services.AddHostedService(_ => _.GetRequiredService<Payroll>());

        // begin-snippet: serverRegistration
        services
            .AddScry<SampleContext>(_ =>
            {
                // Holiday is a [QueryablePoco]: it has no table, so the server supplies its rows. Every
                // [QueryablePoco] type must be registered here or AddScry throws at startup.
                _.AddPocoSource(Holiday.Seed());
                // Department.Handbook and Employee.Photo are [Attachment]s, and one exposed without a
                // check is a startup failure. Registered here rather than by [AttachmentWith] because
                // the model project references the annotations alone and has no server type to name.
                _.AddAttachmentPolicy<Department, HandbookPolicy>();
                _.AddAttachmentPolicy<Employee, PhotoPolicy>();
                _.MaxPageSize = 200;

                // What the model's comments say, in the explorer and in the TypeScript samples. Off
                // unless asked for, since whoever may read the description then reads them too.
                _.DescribeComments = true;

                // begin-snippet: addCachedPolicy
                // A row policy too slow to run per row in SQL: it runs in C#, and the server remembers
                // what it answered. Revision tells it which rows changed and need deciding again.
                _.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);
                // end-snippet

                // begin-snippet: deltaFreshness
                // Repeating a query while nothing has been written is answered 304 rather than run again.
                _.UseDeltaFreshness<SampleContext>();
                // end-snippet

                // What a cached response belongs to. This server has sources whose answers depend on
                // who asked — the row policy above, and Department.Handbook's attachment check — and
                // MapScry refuses to start without this. Every caller here is granted the same rows,
                // whoever the /mailbox page's demo sign-in says they are, so the caller half is a
                // constant; a real app returns its tenant or its principal, and a client signing in as
                // someone else is then never handed the previous one's rows.
                //
                // The grants version is the other half, and is the part worth copying. A response
                // varies by what the caller is allowed to see, and QueryFreshness only watches the
                // database — so a grant changing outside it would move nothing, and a cache holding
                // the old rows would go on answering with rows the caller has since lost.
                // begin-snippet: grantsCacheScope
                _.CacheScope = context => $"sample-{context.RequestServices.GetRequiredService<RegionGrants>().Version}";
                // end-snippet

                // begin-snippet: liveQueryRegistration
                // Live queries are off until a server says how many it will hold open, which also
                // maps the route.
                _.MaxSubscriptions = 100;

                // The change interceptor reports this server's own saves. This watches the database's
                // change marker for what it cannot see: a bulk update, another node, a script.
                _.UseDeltaChanges<SampleContext>();
                // end-snippet

                // Commands: the /commands page and the /live pages' Reprice. Off until a server says
                // how many it will have in flight, which is also what maps the routes — see
                // /docs/commands.md.
                _.UseSampleCommands();

                // begin-snippet: sampleWebCommandMailbox
                // SetEmployeeStatus goes to payroll rather than being handled in the request. The server
                // reports it as pending, and payroll reports how it ended a few seconds later.
                _.AddDispatcher<Payroll>();

                // What became of each command payroll carries, kept for the caller who sent it: every tab
                // and browser they sign in from is told, and reloading the page loses nothing. Kept in
                // this process's memory, which is enough for one node. A restart loses it, as it loses
                // payroll's queue. The caller is the signed-in user, which is ScryOptions.Caller's
                // default, so nothing here names one: see DemoSignIn.
                _.UseCommandMailbox();
                // end-snippet

                // begin-snippet: mcpAccessSample
                // An AI agent's way in: the schema, queries and commands over MCP. Off until a server
                // says what an agent may do.
                _.Mcp = ScryMcpAccess.ReadWrite;
                // end-snippet
            });
        // end-snippet

        // begin-snippet: addSignalRSample
        // For MapScryHub. Scry.Server.SignalR needs nothing registered beyond SignalR itself.
        services.AddSignalR();
        // end-snippet

        // begin-snippet: addScryMcpSample
        // For MapScryMcp.
        services.AddScryMcp();
        // end-snippet

        // Scry's telemetry is dormant until something subscribes; opting in is one AddSource and one
        // AddMeter. See /docs/observability.md for the spans, instruments, and tags.
        // begin-snippet: openTelemetry
        services.AddOpenTelemetry()
            .WithTracing(_ => _.AddSource(ScryInstrumentation.ActivitySourceName))
            .WithMetrics(_ => _.AddMeter(ScryInstrumentation.MeterName));
        // end-snippet

        var app = builder.Build();

        app.UseBlazorFrameworkFiles();
        app.UseStaticFiles();

        // Who the visitor is, for the command mailbox: a name the /mailbox page sets, taken on trust.
        // A demonstration of having a name, not of signing in.
        app.UseDemoSignIn();
        app.MapDemoSignIn();

        // begin-snippet: mapScry
        app.MapScry("/api/query");
        // end-snippet

        // The description as the server writes it when it starts, where the TypeScript integration
        // script asks for it: what it generates is compared with what the description this project's
        // build writes generates. Nothing else sets it, so a server started any other way writes
        // nothing, and the build's file keeps one writer.
        if (Environment.GetEnvironmentVariable("SAMPLE_STARTUP_DESCRIPTION") is { } description)
        {
            app.WriteScryDescription(description);
        }

        // The same queries over a SignalR hub, beside the HTTP endpoints rather than instead of them.
        // What the transport switch on the /live pages connects to: every live query a page holds
        // then shares the one connection. Optional — see /docs/live-queries.md.
        // begin-snippet: mapScryHubSample
        app.MapScryHub("/api/query-hub");
        // end-snippet

        // Point an MCP client at http://localhost:<port>/mcp. A real host puts RequireAuthorization on
        // what this returns; the sample's demo sign-in is not one.
        // begin-snippet: mapScryMcpSample
        app.MapScryMcp("/mcp");
        // end-snippet

        // What the /permissions page drives. None of it is Scry's — it is the sample standing in for
        // the two things only a host can know about a cached policy.
        app.MapGet("/api/grants", (RegionGrants grants) =>
            new GrantState([.. RegionGrants.Regions], [.. grants.For("sample")], grants.Lookups));

        // begin-snippet: invalidateCachedPolicy
        // A grant moved. Nothing about any order changed, so no version column could notice and no
        // query would ever decide those rows again — the cache has to be told, and telling it is part
        // of the authorization path rather than a cache optimization.
        app.MapPost(
            "/api/grants/{region}",
            (string region, bool allowed, RegionGrants grants, ScryPolicyCache cache) =>
            {
                grants.Set("sample", region, allowed);
                cache.InvalidateScope<Order>("sample");
                return Results.NoContent();
            });
        // end-snippet

        // begin-snippet: cachedPolicyReadThrough
        // A row changed. Nobody tells the cache anything here: the next query sees a revision past the
        // watermark this scope was decided up to, and decides that one row on the spot. An insert by
        // any writer at all is correct on its first read for the same reason.
        app.MapPost(
            "/api/orders/{id:int}/touch",
            async (int id, SampleContext data) =>
            {
                var order = await data.Orders.FindAsync(id);
                if (order is null)
                {
                    return Results.NotFound();
                }

                order.Revision = await data.Orders.MaxAsync(_ => _.Revision) + 1;
                await data.SaveChangesAsync();
                return Results.NoContent();
            });
        // end-snippet

        // What the /live pages drive besides the RepriceOrder command, which a client sends and the
        // sample's handler saves through the context: a write the interceptor cannot see.
        // begin-snippet: changesNotify
        // A bulk update never passes through SaveChanges, so no interceptor can see it. The host
        // says what it wrote instead. Without that line the change marker would still catch it a
        // moment later, and the poll after that — but this is at once, and names the entity.
        app.MapPost(
            "/api/orders/reprice-bulk",
            async (SampleContext data, ScryChanges changes) =>
            {
                var orders = data.Orders;
                await orders.ExecuteUpdateAsync(_ => _.SetProperty(order => order.Amount, order => order.Amount + 1));
                changes.Notify<Order>();
                return Results.NoContent();
            });
        // end-snippet

        // begin-snippet: mapExplorer
        app.MapScryExplorer(_ =>
        {
            _.Route = "/scry";
            // This sample always exposes the explorer. The default guard is Development-only — in a real
            // app, run in Development or set EnableGuard to your own check (e.g. an admin authorization).
            _.EnableGuard = _ => true;
        });
        // end-snippet
        app.MapFallbackToFile("index.html");

        await app.RunAsync();
    }

    // Two things about a database EfLocalDb creates get in the way of the change marker Delta reads,
    // and neither is how a database is by default — see /docs/caching.md.
    //
    // EfLocalDb forces delayed durability, for speed: a commit returns before its log records are
    // flushed, and the marker only counts a commit once they are. A write would show up tens of
    // milliseconds after it returned, and a repeat of a query it affected would be answered 304 in
    // between. Put back to the default, the marker has moved by the time the write returns.
    //
    // And Query Store writes to the database with nobody writing, which moves the marker too, so a
    // repeat that should be a 304 would now and then be answered in full. A real database lives with
    // that; a sample that exists to show the 304 is better off without it.
    //
    // The flush is for what the two statements before it wrote themselves, under the setting they
    // were turning off.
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
}

/// <summary>What the /permissions page needs to render: the grants, and how much deciding they cost.</summary>
public record GrantState(IReadOnlyList<string> Regions, IReadOnlyList<string> Granted, int Lookups);
