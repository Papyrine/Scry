using System.Security.Cryptography;
using Brindle.Web.Pages;
using Brindle.Web.Shared;

/// <summary>
/// The real page, rendered against the real API in this process. One page, three callers: what
/// differs between the snapshots was decided on the server.
/// </summary>
/// <remarks>
/// A list in a test has no screen to fit. It asks at once for as many rows as it will ever hold, so
/// here a board is read to its end as soon as it opens: its first page, then whatever is left.
/// Reading only what is scrolled to takes a browser, and the integration tests have one.
/// </remarks>
public class WorkboardPageTests
{
    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    // begin-snippet: brindlePageTest
    [Test]
    [Arguments("priya")]
    [Arguments("tomas")]
    [Arguments("harriet")]
    public async Task TheWorkboardAsEachKindOfCaller(string login)
    {
        await using var context = await PageHost.SignedIn(login);

        var page = context.Render<Workboard>();
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='workboard'] .row").Count > 0,
            patience);

        await Verify(page).UseParameters(login);
    }
    // end-snippet

    [Test]
    public async Task TheBoardOpensWithOneRequest()
    {
        await using var context = await PageHost.SignedIn("priya");

        await Open(context);

        // The first page and the count beside the heading, in one batch.
        var sent = context.Services.GetRequiredService<Traffic>().Requests;
        string[] expected = ["Claim", "Claim"];
        await Assert.That(sent).HasSingleItem();
        await Assert.That(sent[0].Path).IsEqualTo($"{ApiHost.QueryRoute}/batch");
        await Assert.That(sent[0].Batch).IsEquivalentTo(expected);
    }

    // begin-snippet: brindleBoardPages
    [Test]
    public async Task ABoardReadPastItsFirstPageAsksOnceForTheRowsItLacks()
    {
        await using var context = await PageHost.SignedIn("marcus");

        var page = await Open(context, size: 5);
        var total = Total(page);
        await page.WaitForStateAsync(() => page.FindAll(".row").Count == total, patience);

        // The top of the board with its count, then one request by cursor for the rows after it:
        // as long a page as closes the gap, and never one for rows the board already holds.
        var sent = context.Services.GetRequiredService<Traffic>().Requests.Select(_ => _.Path);
        string[] expected = [$"{ApiHost.QueryRoute}/batch", ApiHost.QueryRoute];
        var numbers = page.FindAll(".row td.mono").Select(_ => _.TextContent).ToList();
        await Assert.That(total).IsGreaterThan(10);
        await Assert.That(sent).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(numbers.Distinct().Count()).IsEqualTo(total);
    }
    // end-snippet

    [Test]
    public async Task TypingNarrowsTheBoardToWhatMatches()
    {
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context);

        page.Find("[data-testid='board-search']").Input("gale");
        await page.WaitForStateAsync(() => Count(page) == "1 open" && page.FindAll(".row").Count == 1, patience);

        await Assert.That(page.Find(".row").TextContent).Contains("Roof tiles lifted in overnight gale");

        // What was typed is one more request, however many keys it took.
        await Assert.That(context.Services.GetRequiredService<Traffic>().Requests.Count).IsEqualTo(2);
    }

    [Test]
    public async Task ASearchThatFindsNothingSaysSo()
    {
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context);

        page.Find("[data-testid='board-search']").Input("no claim reads like this");
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='board-empty']").Count == 1, patience);

        await Assert.That(page.Find("[data-testid='board-empty']").TextContent).IsEqualTo("No claim matches.");
        await Assert.That(Count(page)).IsEqualTo("0 open");
    }

    [Test]
    public async Task AClosedClaimKeepsItsDateAndSaysOnlyThatItIsClosed()
    {
        // Every claim has a promise date, since the board is ordered by it. One that is closed has
        // nothing outstanding, and the page says so in place of how many days late it would be.
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context);

        page.Find("[data-testid='stage-closed']").Click();
        await page.WaitForStateAsync(() => Count(page).EndsWith(" closed", StringComparison.Ordinal), patience);
        var total = Total(page);
        await page.WaitForStateAsync(() => page.FindAll(".row").Count == total, patience);

        var promises = page.FindAll(".row td:nth-child(7)").Select(_ => _.TextContent.Trim()).Distinct();
        string[] expected = ["Closed"];
        await Assert.That(total).IsGreaterThan(0);
        await Assert.That(promises).IsEquivalentTo(expected);
    }

    [Test]
    [Arguments("marcus", true)]
    [Arguments("felix", true)]
    [Arguments("priya", false)]
    [Arguments("harriet", false)]
    public async Task ARegionCanBeChosenByThoseWhoReadMoreThanOne(string login, bool offered)
    {
        await using var context = await PageHost.SignedIn(login);

        var page = await Open(context);

        // Drawn from reference data that came with the sign-in: the page itself asked once, for its claims.
        await Assert.That(page.FindAll("[data-testid='board-region']").Count).IsEqualTo(offered ? 1 : 0);
        await Assert.That(context.Services.GetRequiredService<Traffic>().Requests).HasSingleItem();
    }

    [Test]
    public async Task ChoosingARegionLeavesThatRegionsClaims()
    {
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context);
        var options = page.FindAll("[data-testid='board-region'] option");
        var north = options.Single(_ => _.TextContent == "North").GetAttribute("value");

        await page.Find("[data-testid='board-region']").ChangeAsync(new() {Value = north});
        await page.WaitForStateAsync(
            () => page.Find("[data-testid='board-count']").TextContent == "5 open",
            TimeSpan.FromSeconds(20));

        // An adjuster in the North is answered with these five by her policy. A supervisor asks for them.
        await Assert.That(options.Select(_ => _.TextContent)).IsEquivalentTo(["Any region", "Midlands", "North", "South", "West"], CollectionOrdering.Matching);
    }

    // begin-snippet: brindleArchiveOffered
    [Test]
    [Arguments("marcus", true)]
    [Arguments("olive", true)]
    [Arguments("priya", false)]
    [Arguments("harriet", false)]
    public async Task TheArchiveIsOfferedToThoseTheServerSaysMayReadIt(string login, bool offered)
    {
        // The page has no list of roles. It reads the capability, which the server decided.
        await using var context = await PageHost.SignedIn(login);

        var page = await Open(context);

        await Assert.That(page.FindAll("[data-testid='stage-archived']").Count).IsEqualTo(offered ? 1 : 0);
    }
    // end-snippet

    [Test]
    public async Task TheArchiveListsWhatNoOtherStageDoes()
    {
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context);
        var listed = page.FindAll(".row td.mono").Select(_ => _.TextContent).ToList();

        page.Find("[data-testid='stage-archived']").Click();
        await page.WaitForStateAsync(() => Count(page).EndsWith(" archived", StringComparison.Ordinal), patience);
        var total = Total(page);
        await page.WaitForStateAsync(() => page.FindAll(".row").Count == total, patience);

        var archived = page.FindAll(".row td.mono").Select(_ => _.TextContent).ToList();
        await Assert.That(total).IsGreaterThan(0);
        await Assert.That(archived.Intersect(listed)).IsEmpty();
        await Assert.That(page.FindAll("[role='alert']")).IsEmpty();
    }

    [Test]
    public async Task ABoardTheServerRefusesIsSaidSoOnThePage()
    {
        // The page offers the archive to nobody the server would refuse. Were it to, by a role
        // changed since it asked, the refusal is a notice on the page and not the end of the app.
        await using var context = await PageHost.SignedIn("priya");
        context.Services.GetRequiredService<BoardState>().Filter = new(Stage: Stage.Archived);

        var page = context.Render<Workboard>();
        await page.WaitForStateAsync(() => page.FindAll("[role='alert']").Count == 1, patience);

        await Assert.That(page.Find("[role='alert']").TextContent).IsEqualTo("You do not have access to this.");
        await Assert.That(page.FindAll("[data-testid='stage-archived']")).IsEmpty();
    }

    [Test]
    public async Task TheBoardIsFoundAsItWasLeft()
    {
        // Opening a claim and coming back is a new page each time. What it was narrowed to is kept
        // beside it, for as long as the app is open.
        await using var context = await PageHost.SignedIn("marcus");
        var left = await Open(context);
        left.Find("[data-testid='board-search']").Input("gale");
        left.Find("[data-testid='stage-all']").Click();
        await left.WaitForStateAsync(() => Count(left) == "1 claim", patience);

        var back = await Open(context);

        await Assert.That(Count(back)).IsEqualTo("1 claim");
        await Assert.That(back.Find("[data-testid='board-search']").GetAttribute("value")).IsEqualTo("gale");
        await Assert.That(back.Find("[data-testid='stage-all']").GetAttribute("aria-pressed")).IsEqualTo("true");
    }

    // begin-snippet: brindleLostCursor
    [Test]
    public async Task ABoardWhoseCursorTheServerNoLongerTakesStartsAgain()
    {
        // A server of this test's own, because its key is about to change under it: what a caller
        // sees when the node that sealed their cursor is replaced by one holding another key.
        await using var app = await BrindleApp.Start("LostCursor");
        await using var context = await PageHost.SignedIn("marcus", app: app);
        var traffic = context.Services.GetRequiredService<Traffic>();
        var options = app.Services.GetRequiredService<ScryOptions>();
        var changed = false;
        traffic.Before = request =>
        {
            // The first request for a second page finds the server no longer able to open its cursor.
            if (!changed &&
                request.RequestUri!.AbsolutePath == ApiHost.QueryRoute)
            {
                changed = true;
                options.CursorKey = RandomNumberGenerator.GetBytes(32);
            }
        };

        var page = await Open(context, size: 5);
        var total = Total(page);
        await page.WaitForStateAsync(() => page.FindAll(".row").Count == total, patience);

        // Refused, begun again from the top, and read to the end under the new key. Nobody is shown
        // an error for it: every row is still there.
        string[] opening = [$"{ApiHost.QueryRoute}/batch", ApiHost.QueryRoute, $"{ApiHost.QueryRoute}/batch", ApiHost.QueryRoute];
        await Assert.That(traffic.Requests.Take(4).Select(_ => _.Path)).IsEquivalentTo(opening, CollectionOrdering.Matching);
        await Assert.That(page.FindAll("[role='alert']")).IsEmpty();
    }
    // end-snippet

    [Test]
    public async Task WithTheLensOnTheTableSaysWhatIsBehindIt()
    {
        await using var context = await PageHost.SignedIn("priya", lens: true);

        var page = await Open(context);

        var region = page.Find("[data-lens-region='Claims']");
        var features = region
            .QuerySelectorAll("[data-lens-feature]")
            .Select(_ => _.GetAttribute("data-lens-feature") ?? "")
            .ToList();
        string[] expected =
        [
            "typed-queries",
            "projections",
            "functions",
            "keyset-paging",
            "batching",
            "row-policies",
            "masks",
            "query-filters",
            "capabilities",
            "caching",
            "live-queries",
            "change-signals"
        ];

        await Assert.That(features).IsEquivalentTo(expected);
    }

    [Test]
    public async Task WithTheLensOffThePageCarriesNoTraceOfIt()
    {
        await using var context = await PageHost.SignedIn("priya");

        var page = await Open(context);

        await Assert.That(page.Markup).DoesNotContain("lens");
    }

    static async Task<IRenderedComponent<Workboard>> Open(BunitContext context, int size = WorkboardQueries.PageSize)
    {
        var page = context.Render<Workboard>(_ => _.Add(board => board.PageSize, size));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='workboard'] .row").Count > 0,
            patience);
        return page;
    }

    static string Count(IRenderedComponent<Workboard> page) =>
        page.Find("[data-testid='board-count']").TextContent;

    // The count beside the heading, as a number: "23 open" is 23.
    static int Total(IRenderedComponent<Workboard> page) =>
        int.Parse(Count(page).Split(' ')[0]);
}
