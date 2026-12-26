/// <summary>
/// The dashboard: ten queries in one request, four of them aggregates over every open claim the
/// caller may read. Asked by a supervisor, who reads all of them, and by an adjuster, whose row
/// policy leaves one region's.
/// </summary>
[Config(typeof(BrindleConfig))]
public class DashboardBenchmarks
{
    BenchApp app = null!;
    BenchDesk desk = null!;

    [Params("marcus", "priya")]
    public string Login { get; set; } = "";

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        desk = await app.As(Login);
    }

    [GlobalCleanup]
    public ValueTask Cleanup() =>
        app.DisposeAsync();

    [Benchmark]
    public Task<Dashboard> Whole() =>
        desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);
}
