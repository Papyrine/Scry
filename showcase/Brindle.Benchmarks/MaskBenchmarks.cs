/// <summary>
/// One query that reads a masked member, asked by two people who may read every claim: a supervisor,
/// who is shown the fraud score, and finance, who is not. The rows are the same rows, so what
/// differs is the mask.
/// </summary>
[Config(typeof(BrindleConfig))]
public class MaskBenchmarks
{
    BenchApp app = null!;
    BenchDesk shown = null!;
    BenchDesk hidden = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        shown = await app.As("marcus");
        hidden = await app.As("felix");
    }

    [GlobalCleanup]
    public ValueTask Cleanup() =>
        app.DisposeAsync();

    [Benchmark(Baseline = true)]
    public Task<List<Scored>> Shown() =>
        Scores(shown.Query);

    [Benchmark]
    public Task<List<Scored>> Hidden() =>
        Scores(hidden.Query);

    static Task<List<Scored>> Scores(ScryQuery query) =>
        query.Claim
            .OrderBy(_ => _.DueAt)
            .ThenBy(_ => _.Id)
            .Take(100)
            .Select(_ => new Scored(_.Id, _.Number, _.FraudScore))
            .ToListAsync();
}

public sealed record Scored(int Id, string Number, int? FraudScore);
