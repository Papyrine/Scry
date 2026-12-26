/// <summary>
/// The workboard: its top, and a page a long way down it reached two ways. A cursor says where the
/// last page ended, and the database seeks to it on the board's index; a count of rows to skip has
/// the database read every one of them first.
/// </summary>
// begin-snippet: brindleBenchBoard
[Config(typeof(BrindleConfig))]
public class WorkboardBenchmarks
{
    static readonly BoardFilter everything = new(Stage: Stage.All);

    BenchApp app = null!;
    BenchDesk desk = null!;
    string cursor = null!;

    /// <summary>How many pages down the board the two deep pages are.</summary>
    [Params(1, 40, 400)]
    public int PagesDown { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        desk = await app.As("marcus");

        // Walked once, a hundred rows at a time, to find where the page to be timed starts.
        var page = (await desk.Scry.StartBoard(desk.Query, everything, size: 100)).Page;
        var down = 100;
        while (down < PagesDown * WorkboardQueries.PageSize && page.HasMore)
        {
            page = await desk.Query.MoreOfBoard(everything, page.Cursor!, size: 100);
            down += 100;
        }

        cursor = page.Cursor!;
    }

    [GlobalCleanup]
    public ValueTask Cleanup() =>
        app.DisposeAsync();

    /// <summary>The first page and the count of the whole board, as one request.</summary>
    [Benchmark]
    public Task<BoardStart> Top() =>
        desk.Scry.StartBoard(desk.Query, everything);

    /// <summary>The page after a cursor.</summary>
    [Benchmark]
    public Task<ScryPage<WorkboardRow>> ByCursor() =>
        desk.Query.MoreOfBoard(everything, cursor);

    /// <summary>The same page, asked for by how many rows come before it.</summary>
    [Benchmark]
    public Task<List<WorkboardRow>> BySkipping() =>
        desk.Query
            .Board(everything)
            .Skip(PagesDown * WorkboardQueries.PageSize)
            .Take(WorkboardQueries.PageSize)
            .ToListAsync();
}
// end-snippet
