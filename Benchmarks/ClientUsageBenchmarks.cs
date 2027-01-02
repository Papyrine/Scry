namespace Benchmarks;

/// <summary>
/// What recording client usage adds to a query, over the HTTP endpoint. <c>Off</c> is the endpoint with
/// none, and the baseline. <c>On</c> records every request into this process's memory, which is what
/// any store costs the request: one that is kept elsewhere is written to in the background.
/// </summary>
/// <remarks>
/// The query is a predicate of two halves and a projection, so that what is measured includes a filter
/// taken out and split. One row is what it finds: recording reads the request and never the answer, so
/// it costs the same whatever is sent back, and shows most beside the smallest.
/// <para>
/// <c>Alone</c> is the same request added with nothing around it. The endpoint's own time moves by more
/// than that from one run to the next, so it is the arm to read what recording costs from.
/// </para>
/// <para>
/// The request carries the stamp of the server it is sent to, as a generated client's does. One without
/// a stamp is not recorded, and would measure nothing.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 5, iterationCount: 15)]
public class ClientUsageBenchmarks
{
    WebApplication off = null!;
    WebApplication on = null!;
    HttpClient offClient = null!;
    HttpClient onClient = null!;
    ScryMemoryUsageStore store = new();
    QueryRequest request = null!;
    string requestJson = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        off = await Start(_ => { });
        on = await Start(_ => _.UseClientUsage(store));
        offClient = off.GetTestClient();
        onClient = on.GetTestClient();
        request = Requests.Filtered() with
        {
            Root = "MemRow",
            Stamp = on.Services.GetRequiredService<ScryProcessor>().SchemaStamp
        };
        requestJson = ScryJson.Serialize(request);

        // Warm both, and check that they are what they say: the same answer, recorded in one of them.
        if (await Off() != await On())
        {
            throw new("Recording changed the bytes of a response, so the arms are not measuring the same answer.");
        }

        if (store.Read().Clients.Single().Shapes.Single().Conditions.Count != 2)
        {
            throw new("The query was not recorded, so the arm is not measuring what it names.");
        }
    }

    static async Task<WebApplication> Start(Action<ScryOptions> configure)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        // As DisclosureBenchmarks does: what a host writes to the console for each request would be a
        // good part of the difference this is here to show.
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<BenchContext>(
            _ => _.UseSqlServer("Server=(localdb)\\scry-benchmarks-never-opens;Database=none"));
        builder.Services.AddScry<BenchContext>(
            options =>
            {
                options.AddPocoSource(_ => MemRow.Seed(3));
                configure(options);
            });

        var app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();
        return app;
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        foreach (var app in new[] {off, on})
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        offClient.Dispose();
        onClient.Dispose();
    }

    [Benchmark(Baseline = true, Description = "client usage off")]
    public Task<string> Off() =>
        Post(offClient);

    [Benchmark(Description = "recorded: its values taken out, its filters split, added to memory")]
    public Task<string> On() =>
        Post(onClient);

    [Benchmark(Description = "the recording alone")]
    public void Alone() =>
        store.Add(request);

    async Task<string> Post(HttpClient http)
    {
        using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
        using var response = await http.PostAsync("/api/query", content);
        return await response.Content.ReadAsStringAsync();
    }
}
