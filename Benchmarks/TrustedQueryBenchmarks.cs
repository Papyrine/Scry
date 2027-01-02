namespace Benchmarks;

/// <summary>
/// What a list of <see cref="ScryOptions.UseTrustedQueries(Action{ScryTrustedQueryOptions})">trusted
/// queries</see> costs a request, and what it costs to refuse one. Prepared as
/// <see cref="PreparationBenchmarks"/> prepares, with no transport and no database, since the lookup is
/// small beside either.
/// </summary>
/// <remarks>
/// <c>Off</c> and <c>Listed</c> are the same query, a predicate of two halves and a projection, on a
/// server with no list and on one whose list it is on: the difference is the lookup.
/// <para>
/// <c>LargestOff</c> and <c>LargestRefused</c> are one request as large as the limits allow: the same
/// query, with a filter of some four thousand nodes that no client sent. With no list it is validated and
/// rebound. With one it is refused, and that is the most a caller can have the list do. A shape no client
/// sent is turned away for less, since nothing of its filters is then told to the audit entry.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 5, iterationCount: 15)]
public class TrustedQueryBenchmarks
{
    string path = null!;
    ScryProcessor off = null!;
    ScryProcessor on = null!;
    BenchContext db = null!;
    QueryRequest listed = null!;
    QueryRequest largest = null!;

    [GlobalSetup]
    public void Setup()
    {
        listed = Requests.Filtered();
        largest = Requests.Largest(new ScryOptions(typeof(BenchContext)).MaxExpressionNodes);
        db = BenchContext.Create();
        off = ScryProcessor.Create<BenchContext>(Configure);

        // The list, made as an application's is: what its client sent, kept in a store and exported.
        path = Path.Combine(Path.GetTempPath(), $"scry_bench_trusted_{Guid.NewGuid():N}.json");
        var store = new ScryMemoryUsageStore();
        store.AddClient(off.Describe(), "bench");
        store.Add(listed with {Stamp = off.SchemaStamp});
        store.ExportTrusted(path);
        on = ScryProcessor.Create<BenchContext>(
            _ =>
            {
                Configure(_);
                _.UseTrustedQueries(trusted => trusted.Load(path));
            });

        // Each arm run once, and held to what it says it is.
        Off();
        Listed();
        LargestOff();
        LargestRefused();
    }

    static void Configure(ScryOptions options) =>
        options.AddPocoSource(_ => MemRow.Seed(1));

    [GlobalCleanup]
    public void Cleanup()
    {
        db.Dispose();
        File.Delete(path);
    }

    [Benchmark(Baseline = true, Description = "no list")]
    public ScryStreamMarker Off() =>
        off.Stream(listed, db).Begin;

    [Benchmark(Description = "on the list")]
    public ScryStreamMarker Listed() =>
        on.Stream(listed, db).Begin;

    [Benchmark(Description = "the largest request, no list")]
    public ScryStreamMarker LargestOff() =>
        off.Stream(largest, db).Begin;

    [Benchmark(Description = "the largest request, refused")]
    public string LargestRefused()
    {
        try
        {
            on.Stream(largest, db);
        }
        catch (ScryValidationException exception) when (exception.Unlisted)
        {
            return exception.Message;
        }

        throw new("The request was answered, so the arm is not measuring a refusal.");
    }
}
