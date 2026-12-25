using Brindle.Web.Pages;

/// <summary>
/// The claim's page, rendered against the real API. One component and one request, whoever opens
/// it: every difference between these snapshots is something the server did not send.
/// </summary>
public class ClaimPageTests
{
    [Test]
    [Arguments("priya")]
    [Arguments("marcus")]
    [Arguments("felix")]
    public async Task TheKitchenFireAsEachDesk(string login)
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn(login);

        var page = await Open(context, Stories.Kitchen(app));

        await Verify(page).UseParameters(login);
    }

    [Test]
    [Arguments("harriet")]
    [Arguments("tomas")]
    public async Task TheRoofAsItsCustomerAndItsRoofer(string login)
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn(login);

        var page = await Open(context, Stories.Roof(app));

        await Verify(page).UseParameters(login);
    }

    // begin-snippet: brindlePageBudget
    [Test]
    [Arguments("marcus", 10)]
    [Arguments("harriet", 6)]
    [Arguments("tomas", 5)]
    public async Task ThePageIsOneRoundTripWhoeverOpensIt(string login, int queries)
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn(login);

        await Open(context, Stories.Roof(app));

        // A page with less on it asks for less, and still asks once.
        var sent = context.Services.GetRequiredService<Traffic>().Requests;
        await Assert.That(sent).HasSingleItem();
        await Assert.That(sent[0].Batch.Count).IsEqualTo(queries);
    }
    // end-snippet

    [Test]
    public async Task AMaskedValueSaysItWasNotSentAndIsNotInThePage()
    {
        // An adjuster's page has a place for the fraud score, and nothing to put in it. Edwin's
        // kitchen scores 12, and the supervisor's page says so.
        var app = await SharedApp.Instance;
        var kitchen = Stories.Kitchen(app);
        await using var adjuster = await PageHost.SignedIn("priya");
        await using var supervisor = await PageHost.SignedIn("marcus");

        var hidden = (await Open(adjuster, kitchen)).Find("[data-testid='fraud-score']");
        var shown = (await Open(supervisor, kitchen)).Find("[data-testid='fraud-score']");

        await Assert.That(hidden.TextContent).Contains("Not shown");
        await Assert.That(hidden.TextContent).DoesNotContain("12");
        await Assert.That(shown.QuerySelector(".score")!.TextContent).IsEqualTo("12");
    }

    [Test]
    public async Task AnArchivedClaimOpensForACallerWithTheArchiveAndSaysWhatItIs()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus");

        var page = await Open(context, Stories.Archived(app));

        await Assert.That(page.Find("[data-testid='archived']").TextContent).IsEqualTo("Archived");

        // Still the one request, and asked past the filter because this caller may.
        await Assert.That(context.Services.GetRequiredService<Traffic>().Requests).HasSingleItem();
    }

    [Test]
    public async Task AnArchivedClaimIsNotThereForACallerWithoutTheArchive()
    {
        // Sam keeps the desk running and reads every region's claims. The archive is not his, so
        // his page asks as any query does, and the filter answers.
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("sam");

        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, Stories.Archived(app)));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='no-claim']").Count == 1,
            TimeSpan.FromSeconds(20));

        await Assert.That(page.FindAll("[role='alert']").Count).IsEqualTo(1);
    }

    [Test]
    public async Task AClaimTheCallerMayNotReadIsNotThere()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("priya");

        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, Stories.Burglary(app)));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='no-claim']").Count == 1,
            TimeSpan.FromSeconds(20));

        await Assert.That(page.FindAll("[data-testid='claim']")).IsEmpty();
    }

    [Test]
    public async Task WithTheLensOnEveryPartOfThePageSaysWhatIsBehindIt()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus", lens: true);

        var page = await Open(context, Stories.Kitchen(app));

        var regions = page
            .FindAll("[data-lens-region]")
            .ToDictionary(
                _ => _.GetAttribute("data-lens-region") ?? "",
                _ => string.Join(
                    ", ",
                    _.QuerySelectorAll("[data-lens-feature]").Select(feature => feature.GetAttribute("data-lens-feature"))));

        await Verify(regions);
    }

    [Test]
    public async Task WithTheLensOffThePageCarriesNoTraceOfIt()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus");

        var page = await Open(context, Stories.Kitchen(app));

        await Assert.That(page.Markup).DoesNotContain("lens");
    }

    static async Task<IRenderedComponent<ClaimPage>> Open(BunitContext context, int id)
    {
        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, id));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='claim']").Count == 1,
            TimeSpan.FromSeconds(20));
        return page;
    }
}
