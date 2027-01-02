using System.Runtime.CompilerServices;
using Microsoft.Extensions.Hosting;

/// <summary>
/// A server holding to a list its client's test wrote, asked over every way in: what the client was
/// built to ask is answered with the bytes it always was, and anything else is refused wherever it comes
/// in, an entry of a batch by itself.
/// </summary>
[NotInParallel(nameof(TrustedQueryTests))]
[DependsOn<HttpRoundTripTests.StaleClient>(nameof(HttpRoundTripTests.StaleClient.AClientThatDoesNotKnowRetriesInABody), ProceedOnFailure = true)]
public class TrustedQueryTests
{
    record NameRow(string Name);

    static SqlDatabase<SampleContext> database = null!;

    [Before(Class)]
    public static async Task BuildDatabase() =>
        database = await SampleData.Instance.Build();

    [After(Class)]
    public static async Task DropDatabase() =>
        await database.DisposeAsync();

    // Beside this file, and committed: what the servers below answer.
    static string List([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "trusted-queries.json");

    // begin-snippet: trustedQueriesExport
    // Asks everything the client asks, through the client itself, of a server that refuses nothing and
    // records into a store of this test's own. A query that was added or changed fails it once, and
    // leaves the list to be reviewed and committed.
    [Test]
    public async Task TheListIsWhatTheClientAsks()
    {
        var store = new ScryMemoryUsageStore();
        await using var server = await Start(_ => _.UseClientUsage(store, usage => usage.Release = "2027.1"));

        await AskEverything(server.Client);

        var changes = store.ExportTrusted(List());
        await Assert.That(changes).IsEmpty();
    }
    // end-snippet

    // begin-snippet: trustedQueriesAsked
    // Each query the client has, asked once, with every filter of it that is optional. The queries are
    // the client's own: one written here for the test would be let in with them.
    static async Task AskEverything(ScryClient client)
    {
        await Queries.Names(client, search: "a").ToListAsync();
        await Queries.Departments(client).CountAsync();
        await foreach (var _ in Queries.Holidays(client).ToAsyncEnumerable())
        {
        }

        await foreach (var _ in Queries.Orders(client, region: "North").LiveCount())
        {
            break;
        }
    }
    // end-snippet

    static class Queries
    {
        public static IQueryable<NameRow> Names(ScryClient client, string? search = null)
        {
            IQueryable<EmployeeQueryModel> employees = new ScryQuery(client).Employee;
            if (search is not null)
            {
                employees = employees.Where(_ => _.Name.Contains(search));
            }

            return employees
                .OrderBy(_ => _.Name)
                .Select(_ => new NameRow(_.Name));
        }

        public static IQueryable<DepartmentQueryModel> Departments(ScryClient client) =>
            new ScryQuery(client).Department;

        public static IQueryable<NameRow> Holidays(ScryClient client) =>
            new ScryQuery(client).Holiday.Select(_ => new NameRow(_.Name));

        public static IQueryable<OrderQueryModel> Orders(ScryClient client, string region) =>
            new ScryQuery(client).Order.Where(_ => _.Region == region);

        // On no list: its shape is another's, and this filter of it is nobody's.
        public static IQueryable<NameRow> Active(ScryClient client) =>
            new ScryQuery(client).Employee
                .Where(_ => _.Active)
                .OrderBy(_ => _.Name)
                .Select(_ => new NameRow(_.Name));
    }

    static readonly QueryRequest listed = Queries.Names(Offline(), "a").ToScryRequest();

    static readonly QueryRequest unlisted = Queries.Active(Offline()).ToScryRequest();

    static ScryClient Offline() =>
        new((_, _) => throw new("Nothing is sent."));

    // Each way a request can be put to the endpoints, by name.
    static readonly string[] ways = ["GET", "POST", "QUERY", "batch by GET", "batch by POST", "stream", "live by POST", "live by QUERY"];

    [Test]
    public async Task AListedQueryHasTheBytesItHadByEveryWayIn()
    {
        await using var without = await Start();
        await using var with = await Start(Enforced);

        foreach (var way in ways)
        {
            var before = await without.Send(way, listed);
            var after = await with.Send(way, listed);
            using (Assert.Multiple())
            {
                await Assert.That(after.Status).IsEqualTo(HttpStatusCode.OK).Because(way);
                await Assert.That(after.Body).IsEqualTo(before.Body).Because(way);
                await Assert.That(after.Headers).IsEqualTo(before.Headers).Because(way);
            }
        }
    }

    [Test]
    public async Task AnUnlistedQueryIsRefusedByEveryWayIn()
    {
        await using var with = await Start(Enforced);

        foreach (var way in ways)
        {
            var (status, body, _) = await with.Send(way, unlisted);

            // A batch is answered, and the entry inside it is refused.
            var batched = way.StartsWith("batch", StringComparison.Ordinal);
            using (Assert.Multiple())
            {
                await Assert.That(status).IsEqualTo(batched ? HttpStatusCode.OK : HttpStatusCode.BadRequest).Because(way);
                await Assert.That(body).Contains("This server answers only the queries its clients were built with, and this is not one of them.").Because(way);
                await Assert.That(body).Contains("\"code\":\"UnlistedQuery\"").Because(way);
                await Assert.That(body).DoesNotContain("Alice").Because(way);
                await Assert.That(body).DoesNotContain("Active").Because(way);
            }
        }

        await Assert.That(with.Audited.Select(_ => _.Unlisted)).IsEquivalentTo(Enumerable.Repeat<ScryUnlistedOutcome?>(ScryUnlistedOutcome.Refused, ways.Length));
        await Assert.That(with.Audited.Select(_ => _.UnlistedReason)).All(_ => _!.Contains("""{"$type":"member","path":"Active"}"""));
    }

    // Three entries, and the one in the middle is nobody's.
    [Test]
    [Arguments("batch by GET")]
    [Arguments("batch by POST")]
    public async Task OneEntryOfABatchIsRefusedAlone(string way)
    {
        await using var with = await Start(Enforced);

        var (status, body, _) = await with.Send(way, listed, unlisted, listed);

        var results = ScryJson.DeserializeBatchResponse(body).Results;
        using (Assert.Multiple())
        {
            await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(results.Select(_ => _.Code)).IsEquivalentTo([ScryErrorCode.Unknown, ScryErrorCode.UnlistedQuery, ScryErrorCode.Unknown], CollectionOrdering.Matching);
            await Assert.That(results.Select(_ => _.Response?.Payload.GetArrayLength())).IsEquivalentTo(new int?[] {3, null, 3}, CollectionOrdering.Matching);
            await Assert.That(results[1].Status).IsEqualTo(HttpStatusCode.BadRequest);
        }
    }

    // As the client sees it: an exception with the code, one entry of a batch alone, and a live query that
    // ends and is not asked again.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheClientIsToldByTheCode(bool hub)
    {
        await using var server = await Start(Enforced);
        await using var connection = hub ? await server.Connect() : null;
        var client = connection is null ? server.Client : ScrySignalRClient.Create(connection);

        static async Task<ScryErrorCode> Code(Func<Task> ask) =>
            (await Assert.ThrowsExactlyAsync<ScryRequestException>(ask))!.Code;

        var batch = client.Batch();
        var known = Queries.Names(client).InBatch(batch).ToListAsync();
        var unknown = Queries.Active(client).InBatch(batch).ToListAsync();
        await batch.SendAsync();

        using (Assert.Multiple())
        {
            await Assert.That(await Code(() => Queries.Active(client).ToListAsync())).IsEqualTo(ScryErrorCode.UnlistedQuery);
            await Assert.That(await Code(() => unknown)).IsEqualTo(ScryErrorCode.UnlistedQuery);
            await Assert.That(await known).IsNotEmpty();
            await Assert.That(await Code(
                async () =>
                {
                    await foreach (var _ in Queries.Active(client).ToAsyncEnumerable())
                    {
                    }
                })).IsEqualTo(ScryErrorCode.UnlistedQuery);

            // What it was built to ask it is answered.
            await AskEverything(client);
        }

        var before = server.Audited.Count;
        var refused = await Code(
            async () =>
            {
                await foreach (var _ in Queries.Active(client).Live())
                {
                }
            });
        await Task.Delay(300);

        using (Assert.Multiple())
        {
            await Assert.That(refused).IsEqualTo(ScryErrorCode.UnlistedQuery);
            await Assert.That(server.Audited.Count - before).IsEqualTo(1);
        }
    }

    // Each run of a live query is looked up, and not the first alone.
    [Test]
    public async Task EveryRunOfALiveQueryIsLookedUp()
    {
        await using var server = await Start(
            options => options.UseTrustedQueries(
                _ =>
                {
                    _.Load(List());
                    _.ReportOnly = true;
                }));

        await using var answers = Queries.Active(server.Client)
            .Live()
            .GetAsyncEnumerator();
        await answers.MoveNextAsync();
        server.Changes.NotifyAll();
        while (server.Audited.Count < 2)
        {
            await Task.Delay(20);
        }

        using (Assert.Multiple())
        {
            await Assert.That(server.Audited.Select(_ => _.Subscribed)).All(_ => _);
            await Assert.That(server.Audited.Select(_ => _.Unlisted)).All(_ => _ == ScryUnlistedOutcome.Reported);
            await Assert.That(server.Audited.Select(_ => _.Outcome)).All(_ => _ == ScryQueryOutcome.Success);
        }
    }

    // The host's own code is a caller like any other, and so is what shows a query's SQL.
    [Test]
    public async Task TheHostsOwnCodeIsHeldToTheList()
    {
        await using var server = await Start(Enforced);
        await using var scope = server.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var processor = services.GetRequiredService<ScryProcessor>();
        var data = services.GetRequiredService<SampleContext>();

        foreach (var ask in new Action<QueryRequest>[]
                 {
                     _ => processor.Execute(_, data, services),
                     _ => processor.ToQueryString(_, data, services),
                     _ => processor.Stream(_, data, services)
                 })
        {
            var exception = Assert.ThrowsExactly<ScryValidationException>(() => ask(unlisted));
            await Assert.That(exception.Message).StartsWith("This server answers only the queries its clients were built with");
            await Assert.That(() => ask(listed)).ThrowsNothing();
        }
    }

    // A 304 is given without the query being read, so a tag from before a query came off the list would
    // go on confirming it.
    [Test]
    public async Task ATagFromBeforeTheListIsAnsweredInFullOrRefused()
    {
        static void Fresh(ScryOptions options)
        {
            options.CursorKey = new byte[32];
            options.QueryFreshness = (_, _) => new("1");
            options.CacheScope = _ => "tenant";
        }

        await using var without = await Start(Fresh);
        await using var with = await Start(
            options =>
            {
                Fresh(options);
                Enforced(options);
            });

        static async Task<(HttpStatusCode Status, string? Tag)> Get(Server server, QueryRequest query, string? tag = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/query?{QueryUrl.Parameter}={QueryUrl.Encode(query)}");
            if (tag is not null)
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", tag);
            }

            using var response = await server.Http.SendAsync(request);
            return (response.StatusCode, response.Headers.ETag?.ToString());
        }

        var (_, known) = await Get(without, listed);
        var (_, gone) = await Get(without, unlisted);
        var (_, current) = await Get(with, listed);

        using (Assert.Multiple())
        {
            await Assert.That((await Get(without, unlisted, gone)).Status).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That((await Get(with, unlisted, gone)).Status).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That((await Get(with, listed, known)).Status).IsEqualTo(HttpStatusCode.OK);
            await Assert.That((await Get(with, listed, current)).Status).IsEqualTo(HttpStatusCode.NotModified);
        }
    }

    // An agent writes its own queries, which are on no list, so a server would serve it nothing but
    // refusals. Reported, it is answered and each query of it is in the audit trail.
    [Test]
    public async Task AnAgentIsServedOnlyWhereTheListIsReported()
    {
        static void Mcp(ScryOptions options, bool reportOnly)
        {
            options.Mcp = ScryMcpAccess.Read;
            options.UseTrustedQueries(
                _ =>
                {
                    _.Load(List());
                    _.ReportOnly = reportOnly;
                });
        }

        var refused = (await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Start(_ => Mcp(_, reportOnly: false))))!;
        await using var server = await Start(_ => Mcp(_, reportOnly: true));
        await using var agent = await McpClient.CreateAsync(
            new HttpClientTransport(
                new()
                {
                    Endpoint = new("http://localhost/mcp"),
                    TransportMode = HttpTransportMode.StreamableHttp
                },
                server.Http),
            new()
            {
                // Five seconds otherwise, which a busy machine's first answer takes longer than.
                DiscoverProbeTimeout = TimeSpan.FromMinutes(2)
            });

        var answer = await agent.CallToolAsync(
            "query",
            new Dictionary<string, object?>
            {
                ["root"] = "Employee",
                ["pipeline"] = JsonDocument.Parse("""[{"$type":"count"}]""").RootElement
            });

        using (Assert.Multiple())
        {
            await Assert.That(refused.Message).Contains("an agent's are its own");
            await Assert.That(answer.IsError).IsNotEqualTo(true);
            await Assert.That(server.Audited.Single().Unlisted).IsEqualTo(ScryUnlistedOutcome.Reported);
        }
    }

    // Commands and attachments have a list and a policy of their own, and are not looked up in this one.
    [Test]
    public async Task WhatIsNotAQueryIsNotLookedUp()
    {
        await using var server = await Start(Enforced);

        using var response = await server.Http.PostAsync(
            "/api/query/attachment",
            new StringContent(
                ScryJson.Serialize(AttachmentRequest.Create("Employee", "Photo", [new("1", ClrTypeTag.Int32)])),
                Encoding.UTF8,
                "application/json"));

        await Assert.That(await response.Content.ReadAsStringAsync()).DoesNotContain("UnlistedQuery");
        await Assert.That(server.Audited.Single().Unlisted).IsNull();
    }

    // As an application sets it up: the list beside it, wherever its process was started from, and only
    // reported while somebody is writing a query.
    [Test]
    [Arguments("Development", HttpStatusCode.OK)]
    [Arguments("Production", HttpStatusCode.BadRequest)]
    public async Task AnApplicationFindsTheListInItsOwnFolder(string environment, HttpStatusCode answered)
    {
        await using var server = await Start(
            (options, builder) =>
            {
                // begin-snippet: trustedQueriesSetUp
                options.UseTrustedQueries(
                    _ =>
                    {
                        _.Load(Path.Combine(builder.Environment.ContentRootPath, "trusted-queries.json"));
                        _.ReportOnly = builder.Environment.IsDevelopment();
                    });
                // end-snippet
            },
            new()
            {
                ContentRootPath = Path.GetDirectoryName(List()),
                EnvironmentName = environment
            });

        await Assert.That((await server.Send("GET", listed)).Status).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await server.Send("GET", unlisted)).Status).IsEqualTo(answered);
    }

    static void Enforced(ScryOptions options) =>
        options.UseTrustedQueries(_ => _.Load(List()));

    static Task<Server> Start(Action<ScryOptions>? configure = null) =>
        Start((options, _) => configure?.Invoke(options), new());

    static async Task<Server> Start(Action<ScryOptions, WebApplicationBuilder> configure, WebApplicationOptions application)
    {
        var builder = WebApplication.CreateBuilder(application);
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var services = builder.Services;
        services.AddSignalR();
        services.AddDbContext<SampleContext>(_ => _.UseSqlServer(database.ConnectionString));
        var auditor = new Auditor();
        services.AddSingleton<IScryAuditor>(auditor);
        ScryMcpAccess mcp = default;
        services.AddScry<SampleContext>(options =>
        {
            options.AddPocoSource(Sample.Model.Holiday.Seed());
            options.AddAttachmentPolicy<Sample.Model.Department, AllowAttachmentPolicy>();
            options.AddAttachmentPolicy<Sample.Model.Employee, AllowPhotoAttachmentPolicy>();
            options.MaxSubscriptions = 10;
            configure(options, builder);
            mcp = options.Mcp;
        });
        services.AddScryMcp();

        var app = builder.Build();
        try
        {
            app.MapScry("/api/query");
            app.MapScryHub("/hub");
            if (mcp != ScryMcpAccess.Off)
            {
                app.MapScryMcp("/mcp");
            }

            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        return new(app, auditor);
    }

    sealed class Auditor :
        IScryAuditor
    {
        public ConcurrentQueue<ScryAuditEntry> Entries { get; } = [];

        public void Record(ScryAuditEntry entry) =>
            Entries.Enqueue(entry);
    }

    sealed class Server(WebApplication app, Auditor auditor) :
        IAsyncDisposable
    {
        public HttpClient Http { get; } = app.GetTestClient();

        public ScryClient Client => field ??= ScryClient.ForHttp(Http, "/api/query");

        public IServiceProvider Services => app.Services;

        public ScryChanges Changes => Services.GetRequiredService<ScryProcessor>().Changes;

        public IReadOnlyCollection<ScryAuditEntry> Audited => auditor.Entries;

        public async Task<HubConnection> Connect()
        {
            var connection = new HubConnectionBuilder()
                .WithUrl(
                    "http://localhost/hub",
                    options =>
                    {
                        options.HttpMessageHandlerFactory = _ => app.GetTestServer().CreateHandler();
                        options.Transports = HttpTransportType.LongPolling;
                    })
                .Build();
            await connection.StartAsync();
            return connection;
        }

        // What came back, as bytes read as text: the whole of an answer, or a live query's first.
        public async Task<(HttpStatusCode Status, string Body, string Headers)> Send(string way, params QueryRequest[] queries)
        {
            var batch = QueryBatchRequest.Create(queries);
            var (method, path, body) = way switch
            {
                "GET" => (HttpMethod.Get, $"?{QueryUrl.Parameter}={QueryUrl.Encode(queries[0])}", null),
                "batch by GET" => (HttpMethod.Get, $"/batch?{QueryUrl.Parameter}={QueryUrl.Encode(batch)}", null),
                "batch by POST" => (HttpMethod.Post, "/batch", ScryJson.Serialize(batch)),
                "stream" => (HttpMethod.Post, "/stream", ScryJson.Serialize(queries[0])),
                "live by POST" => (HttpMethod.Post, "/subscribe", ScryJson.Serialize(queries[0])),
                "live by QUERY" => (HttpMethod.Query, "/subscribe", ScryJson.Serialize(queries[0])),
                _ => (new(way), "", ScryJson.Serialize(queries[0]))
            };
            using var request = new HttpRequestMessage(method, $"/api/query{path}");
            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            return (response.StatusCode, await Read(response), response.Headers.ToString());
        }

        static async Task<string> Read(HttpResponseMessage response)
        {
            if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
            {
                return await response.Content.ReadAsStringAsync();
            }

            await using var stream = await response.Content.ReadAsStreamAsync();
            await foreach (var item in SseParser.Create(stream).EnumerateAsync())
            {
                return $"{item.EventType} {item.EventId} {item.Data}";
            }

            return "";
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
