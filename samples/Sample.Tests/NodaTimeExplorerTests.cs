using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using NodaTime;

/// <summary>
/// The explorer over a model with NodaTime members, and over one with none. The page starts without
/// NodaTime and fetches it where the description names one of its types, so what needs a browser is that
/// the runtime finds an assembly loaded that late: Scry.Explorer.Tests has it on the path already.
/// </summary>
[Category("Browser")]
public class NodaTimeExplorerTests :
    BrowserFixture
{
    const string library = "/_framework/NodaTime.dll";

    [Test]
    public async Task AQueryOverNodaTimeMembersRuns()
    {
        await using var app = await Serve();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var page = await NewPageAsync();
        var asked = Asked(page);
        await page.GoToExplorerAsync(address);

        await page.SetEditorValueAsync(
            """
            Query.Sounding
            .Where(_ => _.Day >= new LocalDate(2026, 3, 2) && _.Taken < Instant.FromUtc(2026, 3, 4, 0, 0))
            .OrderByDescending(_ => _.Taken)
            .Select(_ => new { _.Depth, _.Taken })
            """);
        await page.Locator("[data-testid='run']").ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='result-table'] tbody tr:not([aria-hidden])", 60);

        var wire = await page.Locator("[data-testid='wire']").InnerTextAsync();
        var table = await page.Locator("[data-testid='result-table']").InnerTextAsync();
        using (Assert.Multiple())
        {
            await Assert.That(wire).Contains("\"2026-03-02\"").And.Contains("\"2026-03-04T00:00:00Z\"");
            await Assert.That(table).Contains("2026-03-03T06:00:00.000000003Z").And.Contains("2026-03-02T06:00:00.000000002Z");
            await Assert.That(table).DoesNotContain("2026-03-01").And.DoesNotContain("2026-03-04");
            await Assert.That(asked.Count(_ => _.EndsWith(library))).IsEqualTo(1);
        }
    }

    [Test]
    public async Task AModelWithNoneDownloadsNothingMore()
    {
        var page = await NewPageAsync();
        var asked = Asked(page);
        await page.GoToExplorerAsync(BaseUrl);

        using (Assert.Multiple())
        {
            await Assert.That(asked.Any(_ => _.EndsWith("/_framework/Scry.Client.dll"))).IsTrue();
            await Assert.That(asked.Where(_ => _.EndsWith(library))).IsEmpty();
        }
    }

    static ConcurrentQueue<string> Asked(IPage page)
    {
        var asked = new ConcurrentQueue<string>();
        page.Request += (_, request) => asked.Enqueue(request.Url);
        return asked;
    }

    // In this process and over rows held in memory, since the sample's own model has no such member and a
    // database has nothing to add: what each provider does with them is Scry.NodaTime.Tests'.
    static async Task<WebApplication> Serve()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                EnvironmentName = "Development"
            });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<NoDatabase>(_ => _.UseSqlServer("Server=none"));
        builder.Services.AddScry<NoDatabase>(
            options =>
            {
                options.UseNodaTime();
                options.ModelAssembly = typeof(Sounding).Assembly;
                options.AddPocoSource(
                    Enumerable.Range(1, 4)
                        .Select(_ => new Sounding
                        {
                            Depth = _ * 10,
                            Day = new(2026, 3, _),
                            Taken = Instant.FromUtc(2026, 3, _, 6, 0).PlusNanoseconds(_)
                        })
                        .ToList());
            });

        var app = builder.Build();
        app.MapScry("/api/query");
        app.MapScryExplorer();
        await app.StartAsync();
        return app;
    }

    [QueryablePoco]
    public class Sounding
    {
        public int Depth { get; set; }
        public LocalDate Day { get; set; }
        public Instant Taken { get; set; }
    }

    class NoDatabase(DbContextOptions<NoDatabase> options) :
        DbContext(options);
}
