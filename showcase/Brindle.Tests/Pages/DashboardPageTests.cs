using Brindle.Web.Layout;
using Brindle.Web.Pages;

/// <summary>
/// The dashboard's page, rendered against the real API. The page does no arithmetic of its own
/// beyond the length of a bar: what it shows is what the server counted for whoever opened it.
/// </summary>
public class DashboardPageTests
{
    [Test]
    [Arguments("marcus")]
    [Arguments("priya")]
    public async Task TheDashboardAsASupervisorAndAsAnAdjuster(string login)
    {
        await using var context = await PageHost.SignedIn(login);

        var page = await Open(context);

        await Verify(page).UseParameters(login);
    }

    // begin-snippet: brindleDashboardBudget
    [Test]
    public async Task TheWholePageIsOneRoundTrip()
    {
        await using var context = await PageHost.SignedIn("marcus");

        await Open(context);

        var sent = context.Services.GetRequiredService<Traffic>().Requests;
        await Assert.That(sent).HasSingleItem();
        await Assert.That(sent[0].Batch.Count).IsEqualTo(10);
    }
    // end-snippet

    [Test]
    public async Task TheHeadlineIsTheBoardCounted()
    {
        // The figure at the head of the dashboard and the count at the head of the workboard are
        // two questions about the same claims, and a desk that read them differently would trust neither.
        await using var context = await PageHost.SignedIn("marcus");

        var dashboard = await Open(context);
        var board = context.Render<Workboard>();
        await board.WaitForStateAsync(
            () => board.FindAll("[data-testid='board-count']").Count == 1,
            TimeSpan.FromSeconds(20));

        var open = dashboard.Find("[data-testid='total-open']").TextContent.Trim();
        await Assert.That(board.Find("[data-testid='board-count']").TextContent).IsEqualTo($"{open} open");
    }

    [Test]
    [Arguments("tomas")]
    [Arguments("harriet")]
    public async Task SomeoneOutsideBrindleIsToldWhatThePageIsForAndNothingIsAsked(string login)
    {
        await using var context = await PageHost.SignedIn(login);

        var page = context.Render<DashboardPage>();

        await Assert.That(page.FindAll("[data-testid='staff-only']").Count).IsEqualTo(1);
        await Assert.That(page.FindAll("[data-testid='totals']")).IsEmpty();
        await Assert.That(context.Services.GetRequiredService<Traffic>().Requests).IsEmpty();
    }

    [Test]
    [Arguments("marcus", true)]
    [Arguments("priya", true)]
    [Arguments("tomas", false)]
    [Arguments("harriet", false)]
    public async Task OnlyStaffAreShownTheWayToIt(string login, bool offered)
    {
        await using var context = await PageHost.SignedIn(login);

        var rail = context.Render<NavRail>();

        await Assert.That(rail.FindAll("[data-testid='nav-dashboard']").Count).IsEqualTo(offered ? 1 : 0);
    }

    [Test]
    public async Task ABarIsDrawnWithoutAStyle()
    {
        // The gateway's content policy refuses an inline style, so a bar's length is an attribute
        // of the drawing. The longest bar in a table is the full width, and the rest are in proportion.
        await using var context = await PageHost.SignedIn("marcus");

        var page = await Open(context);

        await Assert.That(page.Markup).DoesNotContain("style=");
        var bars = page
            .FindAll("[data-testid='regions'] .bar-fill")
            .Select(_ => decimal.Parse(_.GetAttribute("width")!, System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        await Assert.That(bars.Max()).IsEqualTo(140);
        await Assert.That(bars.Min()).IsGreaterThan(0);
        await Assert.That(bars.Min()).IsLessThan(140);
    }

    [Test]
    public async Task WithTheLensOnEveryPartOfThePageSaysWhatIsBehindIt()
    {
        await using var context = await PageHost.SignedIn("marcus", lens: true);

        var page = await Open(context);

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
        await using var context = await PageHost.SignedIn("marcus");

        var page = await Open(context);

        await Assert.That(page.Markup).DoesNotContain("lens");
    }

    static async Task<IRenderedComponent<DashboardPage>> Open(BunitContext context)
    {
        var page = context.Render<DashboardPage>();
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='totals']").Count == 1,
            TimeSpan.FromSeconds(20));
        return page;
    }
}
