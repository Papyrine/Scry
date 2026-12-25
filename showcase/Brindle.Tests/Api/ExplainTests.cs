using System.Net.Http.Json;
using Scry.Linq;

/// <summary>
/// The Lens's one endpoint: the SQL a query would run for whoever asks. It tells more than an
/// answer does, so these hold who is told and where it exists at all.
/// </summary>
public class ExplainTests
{
    [Test]
    public async Task TheSqlIsTheCallersOwn()
    {
        // One query, written once. What each caller's database is sent differs by what the row
        // policy put in it: a region for an adjuster, nothing for a supervisor.
        var app = await SharedApp.Instance;
        var adjuster = await app.As("priya");
        var supervisor = await app.As("marcus");
        var request = adjuster.Query.Workload().ToScryRequest();

        var hers = await new LensClient(adjuster.Http).Explain(request);
        var his = await new LensClient(supervisor.Http).Explain(request);

        await Assert.That(hers.Sql).IsNotNull();
        await Assert.That(his.Sql).IsNotNull();
        await Assert.That(hers.Sql!.Length).IsGreaterThan(his.Sql!.Length);
        await Assert.That(hers.Sql).Contains("[r].[Region] = @region");
        await Assert.That(his.Sql).DoesNotContain("@region");
    }

    [Test]
    public async Task AQueryTheCallerWouldBeRefusedIsNotExplained()
    {
        // The archive is refused to an adjuster as a query, and as a question about a query.
        var app = await SharedApp.Instance;
        var desk = await app.As("priya");
        var request = desk.Query.Claim.IgnoreQueryFilters().Take(5).ToScryRequest();

        var explained = await new LensClient(desk.Http).Explain(request);

        await Assert.That(explained.Sql).IsNull();
        await Assert.That(explained.Refused).IsNotNull();
    }

    [Test]
    public async Task NobodySignedInIsToldNothing()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("priya");
        using var http = app.Anonymous();

        using var response = await http.PostAsync(
            Routes.Explain,
            JsonContent.Create(desk.Query.Workload().ToScryRequest(), options: ScryJson.Options));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // begin-snippet: brindleExplainOff
    [Test]
    public async Task AServerNotToldToExplainHasNoSuchAddress()
    {
        await using var app = await BrindleApp.Start("ExplainOff", _ => _["Brindle:Lens:Explain"] = "false");
        var desk = await app.As("marcus");
        var request = desk.Query.Workload().ToScryRequest();

        using var response = await desk.Http.PostAsync(Routes.Explain, JsonContent.Create(request, options: ScryJson.Options));
        var explained = await new LensClient(desk.Http).Explain(request);

        // Not refused: absent. The Lens says so in place of the SQL, and everything else it shows
        // is the browser's own and needs nothing of the server.
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(explained.Sql).IsNull();
        await Assert.That(explained.Refused).Contains("does not say what it runs");
    }
    // end-snippet
}
