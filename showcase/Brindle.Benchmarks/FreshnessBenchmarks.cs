/// <summary>
/// A query on its own, asked by a client that keeps no answers and by one that sends back the tag
/// of the answer it holds. Nothing is written between askings, so the second is told its copy
/// stands: one read of where the database's log ends, and no rows.
/// </summary>
[Config(typeof(BrindleConfig))]
public class FreshnessBenchmarks
{
    BenchApp app = null!;
    BenchDesk forgetful = null!;
    BenchDesk keeping = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        forgetful = await app.As("marcus");
        keeping = await app.As("marcus", new AnswerCache());

        // The answer the second client then holds.
        await keeping.Query.OpenClaims().Take(100).ToListAsync();
    }

    [GlobalCleanup]
    public ValueTask Cleanup() =>
        app.DisposeAsync();

    [Benchmark(Baseline = true)]
    public Task<List<WorkboardRow>> AnsweredInFull() =>
        forgetful.Query.OpenClaims().Take(100).ToListAsync();

    [Benchmark]
    public Task<List<WorkboardRow>> ToldNothingChanged() =>
        keeping.Query.OpenClaims().Take(100).ToListAsync();
}
