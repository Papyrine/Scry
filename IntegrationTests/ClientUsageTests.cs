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
            store,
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

        await AssertRecorded(app, store, asked);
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

    static async Task AssertRecorded(WebApplication app, ScryMemoryUsageStore store, string[] expected)
    {
        var processor = app.Services.GetRequiredService<ScryProcessor>();
        var client = store.Read().Clients.Single();
        var report = processor.CheckClients(store.Read());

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

    static async Task<WebApplication> Start(ScryMemoryUsageStore store)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSignalR();
        builder.Services.AddDbContext<SampleContext>(_ => _.UseSqlServer(database.ConnectionString));

        builder.Services.AddScry<SampleContext>(options =>
        {
            // begin-snippet: clientUsageTestServer
            options.UseClientUsage(store, _ => _.Release = "2027.1");
            // end-snippet
            options.AddPocoSource(_ => Sample.Model.Holiday.Seed());
            options.AddAttachmentPolicy<Sample.Model.Department, AllowAttachmentPolicy>();
            options.AddAttachmentPolicy<Sample.Model.Employee, AllowPhotoAttachmentPolicy>();
            options.MaxSubscriptions = 10;
        });

        var app = builder.Build();
        app.MapScry("/api/query");
        app.MapScryHub("/hub");
        await app.StartAsync();
        return app;
    }
}
