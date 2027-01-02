/// <summary>
/// What a server keeps of its clients, asked by the generated client over each transport: the same
/// requests leave the same record whichever way they came, and the record passes the check against the
/// model the client was generated from.
/// </summary>
[NotInParallel(nameof(ClientUsageTests))]
[DependsOn<HttpRoundTripTests.StaleClient>(nameof(HttpRoundTripTests.StaleClient.AClientThatDoesNotKnowRetriesInABody), ProceedOnFailure = true)]
public class ClientUsageTests
{
    record NameRow(string Name);

    record PhotoRow(int Id, ScryAttachment? Photo);

    static SqlDatabase<SampleContext> database = null!;

    [Before(Class)]
    public static async Task BuildDatabase() =>
        database = await SampleData.Instance.Build();

    [After(Class)]
    public static async Task DropDatabase() =>
        await database.DisposeAsync();

    [Test]
    public async Task OverHttp()
    {
        var store = new ScryMemoryUsageStore();
        await using var app = await Start(store);
        using var http = app.GetTestClient();
        var client = ScryClient.ForHttp(http, "/api/query");

        await Ask(client);

        // Only here: a hub carries no attachment.
        var photo = await new ScryQuery(client).Employee
            .Where(_ => _.Name == "Alice")
            .Select(_ => new PhotoRow(_.Id, _.Photo))
            .FirstAsync();
        await using var bytes = await photo!.Photo!.OpenAsync();

        await AssertRecorded(
            app,
            store.Read(),
            [
                .. asked,
                """Attachment {"source":"Employee","member":"Photo","keys":["Id"]}, 1 time""",
                "Query Employee, 1 time, 1 condition"
            ]);
    }

    [Test]
    public async Task OverTheHub()
    {
        var store = new ScryMemoryUsageStore();
        await using var app = await Start(store);
        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                "http://localhost/hub",
                options =>
                {
                    options.HttpMessageHandlerFactory = _ => app.GetTestServer().CreateHandler();
                    options.Transports = HttpTransportType.LongPolling;
                })
            .Build();
        await connection.StartAsync();

        await Ask(ScrySignalRClient.Create(connection));

        await AssertRecorded(app, store.Read(), asked);
    }

    // What an agent or a script sends carries no stamp, and says nothing of any client.
    [Test]
    public async Task ARequestWrittenByHandIsNotRecorded()
    {
        var store = new ScryMemoryUsageStore();
        await using var app = await Start(store);
        using var http = app.GetTestClient();
        using var content = new StringContent(
            ScryJson.Serialize(QueryRequest.Create("Department", [new CountOp()])),
            Encoding.UTF8,
            "application/json");

        using var response = await http.PostAsync("/api/query", content);

        response.EnsureSuccessStatusCode();
        await Assert.That(store.Read().Clients.Single().Shapes).IsEmpty();
    }

    // Two nodes that write to one database. The one that is asked writes what it has before it answers,
    // and has from the other what that one last wrote.
    [Test]
    public async Task TheFileOfADeploymentIsWhatEveryNodeOfItWasSent()
    {
        var connectionString = database.ConnectionString;

        void Recorded(ScryOptions options)
        {
            // begin-snippet: clientUsageSqlServer
            options.UseSqlServerClientUsage(
                connectionString,
                _ => _.Schema = "usage",
                _ => _.Release = "2027.1");
            // end-snippet
        }

        await using var first = await Start(Recorded);
        await using (var second = await Start(Recorded))
        {
            await Ask(ScryClient.ForHttp(second.GetTestClient(), "/api/query"));

            // What it has gathered is written as it stops.
            await second.StopAsync();
        }

        await Ask(ScryClient.ForHttp(first.GetTestClient(), "/api/query"));
        using var http = first.GetTestClient();
        using var response = await http.GetAsync("/ops/usage");

        response.EnsureSuccessStatusCode();
        using (Assert.Multiple())
        {
            await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
            await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
        }

        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllBytesAsync(path, await response.Content.ReadAsByteArrayAsync());
            await AssertRecorded(
                first,
                ScryClientUsage.Load(path),
                [
                    "Query Department, 2 times",
                    "Query Employee, 6 times, 2 conditions",
                    "Query Holiday, 2 times",
                    "Query Order, 0 times"
                ]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // What a deployment recorded is what anybody sent it. It is refused as a list of trusted queries
    // whichever way it is carried there: as the file it is, under that list's name, or out of the
    // database and into the one store that writes a list.
    [Test]
    public async Task WhatADeploymentRecordedIsNeverAListOfTrustedQueries()
    {
        var folder = Directory.CreateTempSubdirectory("scry-deployment-").FullName;
        try
        {
            await using var app = await Start(
                _ => _.UseSqlServerClientUsage(
                    database.ConnectionString,
                    sql => sql.Schema = "deployed",
                    usage => usage.Release = "2027.1"));
            using var http = app.GetTestClient();
            await Ask(ScryClient.ForHttp(http, "/api/query"));

            var path = Path.Combine(folder, "trusted-queries.json");
            var recorded = await http.GetByteArrayAsync("/ops/usage");
            await File.WriteAllBytesAsync(path, recorded);

            var loaded = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                await using var started = await Start(_ => _.UseTrustedQueries(trusted => trusted.Load(path)));
            });

            // A store a test may trust, asked to write over it.
            var tested = new ScryMemoryUsageStore();
            await using (var server = await Start(tested))
            {
                await Ask(ScryClient.ForHttp(server.GetTestClient(), "/api/query"));
            }

            var over = Assert.ThrowsExactly<InvalidDataException>(() => tested.ExportTrusted(path));

            // And the same store, given what the database holds.
            var deployed = await app.Services.GetRequiredService<IScryUsageStore>().Read(Cancel.None);
            await tested.Merge(
                [.. deployed.Clients.Select(_ => new ScryUsageEntries(_.Stamp, _.Shapes))],
                new(Shapes: 1_000, Conditions: 1_000, Size: 1_000_000, KeepFrom: null),
                Cancel.None);
            var merged = Assert.ThrowsExactly<InvalidOperationException>(() => tested.ExportTrusted(Path.Combine(folder, "another.json")));

            using (Assert.Multiple())
            {
                await Assert.That(deployed.Clients.Single().Shapes).IsNotEmpty();
                await Assert.That(loaded!.Message).Contains("is not a list of trusted queries");
                await Assert.That(over.Message).Contains("is not a list of trusted queries");
                await Assert.That(merged.Message).Contains("was given what another one holds");
                await Assert.That(Directory.GetFiles(folder)).IsEquivalentTo([path]);
                await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(recorded, CollectionOrdering.Matching);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // It describes the model, so it is behind whatever the host puts in front of it. Where usage is off
    // there is no such address, as there is none for a host that never asked for one.
    [Test]
    public async Task TheFileIsBehindTheHostsGuard()
    {
        await using var guarded = await Start(
            _ => _.UseClientUsage(),
            _ => _.RequireAuthorization());
        await using var off = await Start(
            _ =>
            {
            },
            _ => _.RequireAuthorization());

        using var refused = await guarded.GetTestClient().GetAsync("/ops/usage");
        using var missing = await off.GetTestClient().GetAsync("/ops/usage");

        using (Assert.Multiple())
        {
            await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
            await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
    }

    // Everything a page might do. The first is asked twice with different values, and again in a batch
    // with one filter fewer, and is one shape all the same.
    static async Task Ask(ScryClient client)
    {
        var query = new ScryQuery(client);

        IQueryable<NameRow> Named(IQueryable<EmployeeQueryModel> employees) =>
            employees
                .OrderBy(_ => _.Name)
                .Select(_ => new NameRow(_.Name));

        foreach (var name in (string[]) ["Aaron", "Carol"])
        {
            await Named(query.Employee.Where(_ => _.Active && _.Name != name)).ToListAsync();
        }

        var batch = client.Batch();
        var names = Named(query.Employee.Where(_ => _.Active)).InBatch(batch).ToListAsync();
        var count = query.Department.InBatch(batch).CountAsync();
        await batch.SendAsync();
        await names;
        await count;

        await foreach (var _ in query.Holiday.Select(_ => new NameRow(_.Name)).ToAsyncEnumerable())
        {
        }

        await using var answers = query.Order
            .LiveCount(_ => _.Region == "North")
            .GetAsyncEnumerator();
        await answers.MoveNextAsync();
    }

    static readonly string[] asked =
    [
        "Query Department, 1 time",
        "Query Employee, 3 times, 2 conditions",
        "Query Holiday, 1 time",
        // Held open, and answered as often as its orders change: seen, and not counted.
        "Query Order, 0 times"
    ];

    static async Task AssertRecorded(WebApplication app, ScryClientUsage usage, string[] expected)
    {
        var processor = app.Services.GetRequiredService<ScryProcessor>();
        var client = usage.Clients.Single();
        var report = processor.CheckClients(usage);

        using (Assert.Multiple())
        {
            await Assert.That(client.Name).IsEqualTo("2027.1");
            await Assert.That(client.Shapes.Select(Said).Order(StringComparer.Ordinal)).IsEquivalentTo(expected.Order(StringComparer.Ordinal), CollectionOrdering.Matching);
            await Assert.That(report.Breaks.Select(_ => _.Message)).IsEmpty();
            await Assert.That(report.Risks.Select(_ => _.Message)).IsEmpty();
        }
    }

    static string Said(ScryUsageShape shape)
    {
        var what = shape.Kind == ScryUsageKind.Query ? ScryJson.DeserializeRequest(shape.Shape).Root : shape.Shape;
        var times = shape.Seen.Count == 1 ? "1 time" : $"{shape.Seen.Count} times";
        var conditions = shape.Conditions.Count switch
        {
            0 => "",
            1 => ", 1 condition",
            var count => $", {count} conditions"
        };
        return $"{shape.Kind} {what}, {times}{conditions}";
    }

    static Task<WebApplication> Start(ScryMemoryUsageStore store) =>
        Start(options =>
        {
            // begin-snippet: clientUsageTestServer
            options.UseClientUsage(store, _ => _.Release = "2027.1");
            // end-snippet
        });

    static async Task<WebApplication> Start(Action<ScryOptions> configure, Action<IEndpointConventionBuilder>? guard = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSignalR();
        builder.Services.AddDbContext<SampleContext>(_ => _.UseSqlServer(database.ConnectionString));

        builder.Services.AddAuthorization();
        builder.Services
            .AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, AttachmentTests.RefusingHandler>("Test", _ => { });

        builder.Services.AddScry<SampleContext>(options =>
        {
            configure(options);
            options.AddPocoSource(_ => Sample.Model.Holiday.Seed());
            options.AddAttachmentPolicy<Sample.Model.Department, AllowAttachmentPolicy>();
            options.AddAttachmentPolicy<Sample.Model.Employee, AllowPhotoAttachmentPolicy>();
            options.MaxSubscriptions = 10;
        });

        var app = builder.Build();
        app.MapScry("/api/query");
        app.MapScryHub("/hub");
        var usage = app.MapScryClientUsage("/ops/usage");
        guard?.Invoke(usage);
        await app.StartAsync();
        return app;
    }
}
